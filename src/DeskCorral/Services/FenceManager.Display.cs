using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using DeskCorral.Models;
using DeskCorral.Native;
using DeskCorral.Views;
using Application = System.Windows.Application;

namespace DeskCorral.Services;

public sealed partial class FenceManager
{
    private void InitializeDisplayTopologyOnStartup()
    {
        var monitors = Win32Interop.GetAllMonitorWorkAreasDip();
        _currentDisplaySignature = DisplayTopologyHelper.BuildSignature(monitors);

        bool changed = false;
        if (Settings.AutoAdaptDisplayChanges &&
            Settings.DisplayLayouts.TryGetValue(_currentDisplaySignature, out var savedLayout) &&
            savedLayout.Count > 0)
        {
            var updated = DisplayTopologyHelper.ApplySnapshots(Settings.Fences, savedLayout, monitors);
            changed = updated.Count > 0;
        }

        // 启动越界兜底：防止上次在副屏关闭后，本次单屏启动导致围栏遗留在不可见坐标
        foreach (var fence in Settings.Fences)
        {
            var before = new Rect(fence.Left, fence.Top, fence.Width, fence.Height);
            var clamped = DisplayTopologyHelper.ClampBoundsToMonitors(before, monitors);
            if (Math.Abs(clamped.Left - before.Left) > 0.5 ||
                Math.Abs(clamped.Top - before.Top) > 0.5 ||
                Math.Abs(clamped.Width - before.Width) > 0.5 ||
                Math.Abs(clamped.Height - before.Height) > 0.5)
            {
                fence.Left = clamped.Left;
                fence.Top = clamped.Top;
                fence.Width = clamped.Width;
                fence.Height = clamped.Height;
                changed = true;
            }
        }

        if (Settings.AutoAdaptDisplayChanges && !Settings.DisplayLayouts.ContainsKey(_currentDisplaySignature))
        {
            Settings.DisplayLayouts[_currentDisplaySignature] = DisplayTopologyHelper.CaptureSnapshots(Settings.Fences);
            changed = true;
        }

        if (changed)
        {
            _storage.ScheduleSave(Settings);
        }
    }

    private void SubscribeDisplayEvents()
    {
        if (_displayEventsSubscribed) return;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        _displayEventsSubscribed = true;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            if (_displayChangeDebounceTimer == null)
            {
                _displayChangeDebounceTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(450)
                };
                _displayChangeDebounceTimer.Tick += OnDisplayChangeDebounceTick;
            }
            _displayChangeDebounceTimer.Stop();
            _displayChangeDebounceTimer.Start();
        });
    }

    private void OnDisplayChangeDebounceTick(object? sender, EventArgs e)
    {
        _displayChangeDebounceTimer?.Stop();
        if (_disposed) return;

        foreach (var window in _windows.Values)
        {
            window.InvalidateDisplayPerformanceCache();
        }

        // 远程桌面接入/断开会触发显示变化：重新评估性能模式
        RefreshPerformanceMode();
        HandleDisplayTopologyChanged();
    }

    private void HandleDisplayTopologyChanged()
    {
        var monitors = Win32Interop.GetAllMonitorWorkAreasDip();
        string newSig = DisplayTopologyHelper.BuildSignature(monitors);
        string oldSig = _currentDisplaySignature;

        // 无论是否开启自适应都要跟上实际拓扑，否则 IsDisplayTransitionPending 会一直为 true
        _currentDisplaySignature = newSig;

        if (Settings.AutoAdaptDisplayChanges &&
            !string.Equals(newSig, oldSig, StringComparison.Ordinal))
        {
            // 旧拓扑沿用切换前最后一次稳定记录的布局，不再采样此刻已被系统挤压过的坐标
            CancelAutoArrangeAnimation();
            var changedIds = DisplayLayoutCoordinator.ApplyTopologyChange(
                Settings.DisplayLayouts, oldSig, newSig, monitors, Settings.Fences);

            foreach (var fence in Settings.Fences)
            {
                // 系统可能已直接改动窗口实际尺寸，即使数据未变也重新下发一次坐标
                if (_windows.TryGetValue(fence.Id, out var win))
                {
                    win.ApplySnapshotBounds(
                        new Rect(fence.Left, fence.Top, fence.Width, fence.Height),
                        fence.IsRolledUp);
                }
            }

            SyncEdgeDockFullscreenTimer();
            _storage.ScheduleSave(Settings);
            if (changedIds.Count > 0)
            {
                FencesCollectionChanged?.Invoke();
            }
            return;
        }

        // 即使拓扑签名相同（如任务栏高度或缩放调整），仍执行屏外安全兜底
        ClampAllFencesToVisibleMonitors(showNotification: false);
    }

    private int ApplyBoundsSnapshotsInternal(IReadOnlyList<FenceBoundsSnapshot> snapshots, IReadOnlyList<Rect> monitors)
    {
        CancelAutoArrangeAnimation();
        var updatedIds = DisplayTopologyHelper.ApplySnapshots(Settings.Fences, snapshots, monitors);
        foreach (string id in updatedIds)
        {
            if (_windows.TryGetValue(id, out var win))
            {
                win.ApplySnapshotBounds(
                    new Rect(win.Data.Left, win.Data.Top, win.Data.Width, win.Data.Height),
                    win.Data.IsRolledUp);
            }
        }
        SyncEdgeDockFullscreenTimer();
        return updatedIds.Count;
    }

    /// <summary>
    /// 将所有越界或漂移到断开副屏的围栏一键拉回当前可见显示器工作区。
    /// </summary>
    public int ClampAllFencesToVisibleMonitors(bool showNotification = false)
    {
        var monitors = Win32Interop.GetAllMonitorWorkAreasDip();
        int movedCount = 0;

        foreach (var fence in Settings.Fences)
        {
            var before = new Rect(fence.Left, fence.Top, fence.Width, fence.Height);
            var clamped = DisplayTopologyHelper.ClampBoundsToMonitors(before, monitors);
            if (Math.Abs(clamped.Left - before.Left) > 0.5 ||
                Math.Abs(clamped.Top - before.Top) > 0.5 ||
                Math.Abs(clamped.Width - before.Width) > 0.5 ||
                Math.Abs(clamped.Height - before.Height) > 0.5)
            {
                fence.Left = clamped.Left;
                fence.Top = clamped.Top;
                fence.Width = clamped.Width;
                fence.Height = clamped.Height;
                if (_windows.TryGetValue(fence.Id, out var win))
                {
                    win.ApplySnapshotBounds(clamped, fence.IsRolledUp);
                }
                movedCount++;
            }
        }

        if (movedCount > 0)
        {
            SaveLayout();
            FencesCollectionChanged?.Invoke();
        }

        if (showNotification)
        {
            string msg = movedCount > 0
                ? $"已将 {movedCount} 个屏幕外围栏安全拉回当前可见显示器。"
                : "所有围栏均位于当前可见显示器范围内。";
            _trayService.ShowBalloon("屏幕边界校准完成", msg);
        }

        return movedCount;
    }

    public void PromptSaveLayoutSnapshot(Window? owner = null)
    {
        string defaultName = $"布局方案 {Settings.LayoutSnapshots.Count + 1}";
        var dlg = new InputDialog("保存布局快照", "请输入布局方案名称（如：办公双屏 / 笔记本单屏）：", defaultName, owner);
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.InputText))
        {
            SaveLayoutSnapshot(dlg.InputText.Trim());
        }
    }

    public LayoutSnapshot SaveLayoutSnapshot(string name)
    {
        string trimmed = string.IsNullOrWhiteSpace(name)
            ? $"布局方案 {Settings.LayoutSnapshots.Count + 1}"
            : name.Trim();

        var monitors = Win32Interop.GetAllMonitorWorkAreasDip();
        string sig = DisplayTopologyHelper.BuildSignature(monitors);
        var bounds = DisplayTopologyHelper.CaptureSnapshots(Settings.Fences);

        var existing = Settings.LayoutSnapshots.FirstOrDefault(s =>
            string.Equals(s.Name, trimmed, StringComparison.OrdinalIgnoreCase));

        LayoutSnapshot snapshot;
        if (existing != null)
        {
            existing.DisplaySignature = sig;
            existing.CreatedAtUtc = DateTime.UtcNow;
            existing.Fences = bounds;
            snapshot = existing;
        }
        else
        {
            snapshot = new LayoutSnapshot
            {
                Name = trimmed,
                DisplaySignature = sig,
                CreatedAtUtc = DateTime.UtcNow,
                Fences = bounds
            };
            Settings.LayoutSnapshots.Insert(0, snapshot);
            if (Settings.LayoutSnapshots.Count > MaxNamedLayoutSnapshots)
            {
                Settings.LayoutSnapshots.RemoveRange(
                    MaxNamedLayoutSnapshots,
                    Settings.LayoutSnapshots.Count - MaxNamedLayoutSnapshots);
            }
        }

        SaveLayout();
        SyncTrayLayoutSnapshots();
        LayoutSnapshotsChanged?.Invoke();
        return snapshot;
    }

    public bool ApplyLayoutSnapshot(string snapshotId)
    {
        var snapshot = Settings.LayoutSnapshots.FirstOrDefault(s =>
            string.Equals(s.Id, snapshotId, StringComparison.Ordinal));
        if (snapshot == null)
            return false;

        if (Settings.AreFencesHidden)
        {
            ToggleQuickHide();
        }

        var monitors = Win32Interop.GetAllMonitorWorkAreasDip();
        ApplyBoundsSnapshotsInternal(snapshot.Fences, monitors);
        SaveLayout();
        FencesCollectionChanged?.Invoke();
        return true;
    }

    public bool DeleteLayoutSnapshot(string snapshotId)
    {
        int removed = Settings.LayoutSnapshots.RemoveAll(s =>
            string.Equals(s.Id, snapshotId, StringComparison.Ordinal));
        if (removed == 0)
            return false;

        SaveLayout();
        SyncTrayLayoutSnapshots();
        LayoutSnapshotsChanged?.Invoke();
        return true;
    }

    private void SyncTrayLayoutSnapshots()
    {
        var items = Settings.LayoutSnapshots
            .Select(s => (s.Id, s.Name))
            .ToList();
        _trayService.UpdateLayoutSnapshots(items);
    }

    private void RecordCurrentDisplayLayout()
    {
        if (!Settings.AutoAdaptDisplayChanges || _windows.Count == 0 || string.IsNullOrWhiteSpace(_currentDisplaySignature))
            return;

        // 分辨率切换的防抖窗口内（实际拓扑已变、尚未处理）不记录，避免被动挤压污染旧拓扑布局
        string liveSig = DisplayTopologyHelper.BuildSignature(Win32Interop.GetAllMonitorWorkAreasDip());
        DisplayLayoutCoordinator.TryRecordStableLayout(
            Settings.DisplayLayouts, _currentDisplaySignature, liveSig, Settings.Fences);
    }

    /// <summary>
    /// 显示拓扑已变化但尚未完成自适应处理（DisplaySettingsChanged 防抖期间）。
    /// 期间由系统引起的窗口尺寸变化属于被动变化，不应回写围栏数据。
    /// </summary>
    public bool IsDisplayTransitionPending =>
        DisplayLayoutCoordinator.IsTransitionPending(
            _currentDisplaySignature,
            DisplayTopologyHelper.BuildSignature(Win32Interop.GetAllMonitorWorkAreasDip()));
}
