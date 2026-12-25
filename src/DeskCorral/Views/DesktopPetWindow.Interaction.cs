using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using DeskCorral.Models;
using DeskCorral.Native;
using DeskCorral.Services;

namespace DeskCorral.Views;

public partial class DesktopPetWindow
{
    private void OnPetMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_settings.ClickThrough || _hwnd == IntPtr.Zero) return;

        if (!Win32Interop.GetWindowRect(_hwnd, out _dragStartWindowRectPx))
            return;

        _isDragging = true;
        _dragMoved = false;
        _hasPendingDragMove = false;
        _dragVirtualScreenPx = Win32Interop.GetVirtualScreenPhysicalRect();
        _dragWidthPx = Math.Max(1, _dragStartWindowRectPx.Right - _dragStartWindowRectPx.Left);
        _dragHeightPx = Math.Max(1, _dragStartWindowRectPx.Bottom - _dragStartWindowRectPx.Top);
        _lastDragCommittedX = _dragStartWindowRectPx.Left;
        _lastDragCommittedY = _dragStartWindowRectPx.Top;
        Win32Interop.GetCursorPos(out _dragStartCursorPx);
        _lastDragCursorPx = _dragStartCursorPx;
        CaptureMouse();
        WakeForInput(immediateFrame: false);
        e.Handled = true;
    }

    private void OnPetMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDragging)
        {
            if (LimitPetRendering) WakeForInput();
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            FinishDrag(persistIfMoved: true);
            return;
        }

        // 将 500–1000Hz 高回报率鼠标事件合并到 VSync 垂直同步帧提交，零撕裂且不压垮透明分层窗口
        _hasPendingDragMove = true;
    }

    private void StepDragMove(bool forceFlush = false)
    {
        if (!_isDragging || _hwnd == IntPtr.Zero) return;

        if (!Win32Interop.GetCursorPos(out var curPx)) return;
        bool cursorChanged = curPx.X != _lastDragCursorPx.X || curPx.Y != _lastDragCursorPx.Y;
        if (!forceFlush && !_hasPendingDragMove && !cursorChanged) return;

        _hasPendingDragMove = false;
        _lastDragCursorPx = curPx;

        int dxPx = curPx.X - _dragStartCursorPx.X;
        int dyPx = curPx.Y - _dragStartCursorPx.Y;

        if (!_dragMoved && Math.Abs(dxPx) + Math.Abs(dyPx) < 4)
            return;

        _dragMoved = true;

        var (clampedX, clampedY) = ClampPhysicalPosition(
            _dragStartWindowRectPx.Left + dxPx,
            _dragStartWindowRectPx.Top + dyPx,
            _dragWidthPx,
            _dragHeightPx,
            _dragVirtualScreenPx);

        if (clampedX != _lastDragCommittedX || clampedY != _lastDragCommittedY)
        {
            _lastDragCommittedX = clampedX;
            _lastDragCommittedY = clampedY;
            Win32Interop.MoveWindowAtomic(_hwnd, clampedX, clampedY);
        }
    }

    private void OnPetMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging) return;

        StepDragMove(forceFlush: true);
        bool wasMoved = _dragMoved;
        FinishDrag(persistIfMoved: true);

        if (!wasMoved)
        {
            double now = _clock.Elapsed.TotalMilliseconds;
            if (now - _lastLeftClickMs <= Win32Interop.GetDoubleClickTime())
            {
                _lastLeftClickMs = -10000;
                TriggerFriendlyWave();
            }
            else
            {
                _lastLeftClickMs = now;
                if (_isSleeping)
                {
                    TriggerFriendlyWave();
                }
            }
        }

        e.Handled = true;
    }

    private void OnPetLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_isDragging)
        {
            FinishDrag(persistIfMoved: true);
        }
    }

    private void FinishDrag(bool persistIfMoved)
    {
        StepDragMove(forceFlush: true);
        bool moved = _dragMoved;
        _isDragging = false;
        _dragMoved = false;
        _hasPendingDragMove = false;

        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }

        if (persistIfMoved && moved)
        {
            _settings.Left = Math.Round(Left);
            _settings.Top = Math.Round(Top);
            _onSettingsMutated();
        }
    }

    private void OnPetMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_settings.ClickThrough) return;
        if (LimitPetRendering) WakeForInput();

        double delta = e.Delta > 0 ? 0.1 : -0.1;
        double nextScale = Math.Round(Math.Clamp(_settings.Scale + delta, PetSettings.MinScale, PetSettings.MaxScale), 2);
        if (Math.Abs(nextScale - _settings.Scale) < 0.001) return;

        ApplyScaleCenteredAtomic(nextScale);
        e.Handled = true;
    }

    /// <summary>
    /// 以小猫中心为锚点单次原子更新尺寸与坐标，消除滚轮缩放时 Left/Top/Width/Height 分次写入引发的视觉抖动。
    /// </summary>
    private void ApplyScaleCenteredAtomic(double nextScale)
    {
        _settings.Scale = nextScale;
        double newWDip = Math.Round(CurrentCanvasWidth * nextScale);
        double newHDip = Math.Round(CurrentCanvasHeight * nextScale);

        if (_hwnd != IntPtr.Zero && Win32Interop.GetWindowRect(_hwnd, out var curPx))
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

            int newWPx = Math.Max(1, (int)Math.Round(newWDip * scaleX));
            int newHPx = Math.Max(1, (int)Math.Round(newHDip * scaleY));
            int centerX = (curPx.Left + curPx.Right) / 2;
            int centerY = (curPx.Top + curPx.Bottom) / 2;

            var (clampedX, clampedY) = ClampPhysicalPosition(
                centerX - newWPx / 2,
                centerY - newHPx / 2,
                newWPx,
                newHPx);

            Win32Interop.ApplyWindowBoundsAtomic(_hwnd, clampedX, clampedY, newWPx, newHPx);
        }
        else
        {
            double oldW = Width;
            double oldH = Height;
            Left = Math.Round(Left + (oldW - newWDip) * 0.5);
            Top = Math.Round(Top + (oldH - newHDip) * 0.5);
            Width = newWDip;
            Height = newHDip;
            ClampPositionIntoVirtualScreen();
        }

        _settings.Left = Math.Round(Left);
        _settings.Top = Math.Round(Top);
        _onSettingsMutated();
    }

    private void OnPetMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_settings.ClickThrough) return;
        if (LimitPetRendering) WakeForInput();

        if (_hwnd != IntPtr.Zero)
        {
            Win32Interop.SetForegroundWindow(_hwnd);
        }

        var menu = BuildContextMenu();
        menu.PlacementTarget = this;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private ContextMenu BuildContextMenu()
    {
        var menu = new ContextMenu();

        // 1. 切换毛色 / 形象子菜单（按 4 款猫咪 → 元气柴犬 → 奶油小狗 → 分层皮肤排序）
        var coatMenu = new MenuItem { Header = "切换形象 / 毛色" };
        PetCoat[] orderedCoats =
        [
            PetCoat.White,
            PetCoat.Orange,
            PetCoat.Black,
            PetCoat.Blue,
            PetCoat.Shiba,
            PetCoat.CreamPuppy,
            PetCoat.CustomSkin
        ];
        foreach (PetCoat coat in orderedCoats)
        {
            var item = new MenuItem
            {
                Header = PetPalette.GetDisplayName(coat),
                IsCheckable = true,
                IsChecked = _settings.Coat == coat
            };
            var captured = coat;
            item.Click += (_, _) =>
            {
                _settings.Coat = captured;
                ApplySettings();
                _onSettingsMutated();
            };
            coatMenu.Items.Add(item);
        }
        menu.Items.Add(coatMenu);

        // 1B. 本地分层皮肤包快捷菜单（扫描 %AppData%\DeskCorral\pet-skins\）
        var skinMenu = new MenuItem { Header = "分层皮肤包 (PNG)" };
        var skins = PetSkinPackService.DiscoverSkins();
        if (skins.Count == 0)
        {
            skinMenu.Items.Add(new MenuItem { Header = "（暂无皮肤包，点击下方导入）", IsEnabled = false });
        }
        else
        {
            foreach (var skin in skins)
            {
                var skinItem = new MenuItem
                {
                    Header = skin.DisplayName,
                    IsCheckable = true,
                    IsChecked = _settings.Coat == PetCoat.CustomSkin &&
                                string.Equals(_layeredSkinRig?.LoadedSkinId ?? _settings.CustomSkinId, skin.Id, StringComparison.OrdinalIgnoreCase)
                };
                string capturedId = skin.Id;
                skinItem.Click += (_, _) =>
                {
                    _settings.CustomSkinId = capturedId;
                    _settings.Coat = PetCoat.CustomSkin;
                    ApplySettings();
                    _onSettingsMutated();
                };
                skinMenu.Items.Add(skinItem);
            }
        }
        skinMenu.Items.Add(new Separator());

        var importSkinItem = new MenuItem { Header = "导入皮肤文件夹..." };
        importSkinItem.Click += (_, _) => ImportSkinFolderInteractive();
        skinMenu.Items.Add(importSkinItem);

        var openSkinDirItem = new MenuItem { Header = "打开皮肤目录" };
        openSkinDirItem.Click += (_, _) => OpenSkinsDirectoryInExplorer();
        skinMenu.Items.Add(openSkinDirItem);
        menu.Items.Add(skinMenu);

        // 1C. 键鼠联动与连击徽章快捷开关
        var mouseCompanionItem = new MenuItem
        {
            Header = "显示键鼠联动迷你鼠标",
            IsCheckable = true,
            IsChecked = _settings.ShowMouseCompanion
        };
        mouseCompanionItem.Click += (_, _) =>
        {
            _settings.ShowMouseCompanion = !_settings.ShowMouseCompanion;
            ApplySettings();
            _onSettingsMutated();
        };
        menu.Items.Add(mouseCompanionItem);

        var comboBadgeItem = new MenuItem
        {
            Header = "显示打字连击徽章",
            IsCheckable = true,
            IsChecked = _settings.ShowComboBadge
        };
        comboBadgeItem.Click += (_, _) =>
        {
            _settings.ShowComboBadge = !_settings.ShowComboBadge;
            ApplySettings();
            _onSettingsMutated();
        };
        menu.Items.Add(comboBadgeItem);

        // 2. 尺寸预设子菜单
        var sizeMenu = new MenuItem { Header = "窗口大小" };
        (string Label, double Scale)[] presets =
        [
            ("小巧 (80%)", 0.8),
            ("标准 (100%)", 1.0),
            ("较大 (125%)", 1.25),
            ("超大 (150%)", 1.5)
        ];
        foreach (var (label, scale) in presets)
        {
            var item = new MenuItem
            {
                Header = label,
                IsCheckable = true,
                IsChecked = Math.Abs(_settings.Scale - scale) < 0.05
            };
            double capturedScale = scale;
            item.Click += (_, _) => ApplyScaleCenteredAtomic(capturedScale);
            sizeMenu.Items.Add(item);
        }
        menu.Items.Add(sizeMenu);

        menu.Items.Add(new Separator());

        // 3. 置顶 vs 贴桌面
        var topmostItem = new MenuItem
        {
            Header = "始终置顶悬浮",
            IsCheckable = true,
            IsChecked = _settings.AlwaysOnTop
        };
        topmostItem.Click += (_, _) =>
        {
            _settings.AlwaysOnTop = !_settings.AlwaysOnTop;
            ApplySettings();
            _onSettingsMutated();
        };
        menu.Items.Add(topmostItem);

        // 4. 鼠标穿透
        var clickThroughItem = new MenuItem
        {
            Header = "开启鼠标穿透（可在托盘关闭）",
            IsCheckable = true,
            IsChecked = _settings.ClickThrough
        };
        clickThroughItem.Click += (_, _) =>
        {
            _settings.ClickThrough = !_settings.ClickThrough;
            ApplySettings();
            _onSettingsMutated();
        };
        menu.Items.Add(clickThroughItem);

        menu.Items.Add(new Separator());

        var resetPosItem = new MenuItem { Header = "回到右下角默认位置" };
        resetPosItem.Click += (_, _) => ResetToDefaultPosition();
        menu.Items.Add(resetPosItem);

        var openSettingsItem = new MenuItem { Header = "桌面小猫设置..." };
        openSettingsItem.Click += (_, _) => _onOpenSettingsRequested();
        menu.Items.Add(openSettingsItem);

        menu.Items.Add(new Separator());

        var hideItem = new MenuItem { Header = "隐藏桌面小猫" };
        hideItem.Click += (_, _) => _onHideRequested();
        menu.Items.Add(hideItem);

        return menu;
    }

    public bool ImportSkinFolderInteractive()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择包含 idle.png / left-arm.png / right-arm.png 的皮肤文件夹"
        };
        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FolderName))
            return false;

        var (success, skinId, errorMessage) = PetSkinPackService.ImportSkinFolder(dialog.FolderName);
        if (!success || string.IsNullOrEmpty(skinId))
        {
            MessageBox.Show(errorMessage, "导入分层皮肤失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        _settings.CustomSkinId = skinId;
        _settings.Coat = PetCoat.CustomSkin;
        ApplySettings();
        _onSettingsMutated();
        return true;
    }

    public static void OpenSkinsDirectoryInExplorer()
    {
        string dir = PetSkinPackService.EnsureSkinsRootDirectory();
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch
        {
            // 忽略外部资源管理器拉起失败
        }
    }
}
