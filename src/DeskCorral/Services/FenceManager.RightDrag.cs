using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using DeskCorral.Models;
using DeskCorral.Native;
using DeskCorral.Views;
using Application = System.Windows.Application;

namespace DeskCorral.Services;

/// <summary>
/// 在桌面空白处右键拖动新建围栏（M1）：钩子事件 → 选框浮层 → 创建菜单 → <see cref="CreateFenceAt"/>。
/// </summary>
public sealed partial class FenceManager
{
    private DesktopMarqueeOverlayWindow? _marqueeOverlay;
    private DesktopCreateMenuWindow? _createMenu;
    private PointPx _dragStart;
    private long _latestDragPointPacked;
    private int _dragMovePosted;
    private int _rightDragGeneration;

    private void WireRightDragCreate()
    {
        _hookService.RightDragBegan += (start, current) =>
        {
            Interlocked.Increment(ref _rightDragGeneration);
            Interlocked.Exchange(ref _latestDragPointPacked, Pack(current));
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                CloseCreateMenu();
                _dragStart = start;
                _marqueeOverlay ??= new DesktopMarqueeOverlayWindow();
                _marqueeOverlay.UpdateRect(start, Unpack(Interlocked.Read(ref _latestDragPointPacked)));
            }, DispatcherPriority.Render);
        };

        // 高回报率鼠标：只保留最新坐标，每个渲染帧最多投递一次
        _hookService.RightDragMoved += current =>
        {
            Interlocked.Exchange(ref _latestDragPointPacked, Pack(current));
            if (Interlocked.Exchange(ref _dragMovePosted, 1) != 0) return;
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                Volatile.Write(ref _dragMovePosted, 0);
                _marqueeOverlay?.UpdateRect(_dragStart, Unpack(Interlocked.Read(ref _latestDragPointPacked)));
            }, DispatcherPriority.Render);
        };

        _hookService.RightDragCompleted += (start, end) =>
        {
            int gen = Interlocked.Increment(ref _rightDragGeneration);
            Application.Current?.Dispatcher.BeginInvoke(() => OnRightDragCompleted(start, end, gen));
        };

        _hookService.RightDragCanceled += () =>
        {
            Interlocked.Increment(ref _rightDragGeneration);
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                HideMarquee();
                CloseCreateMenu();
            });
        };

        _hookService.GlobalButtonDown += pt =>
            Application.Current?.Dispatcher.BeginInvoke(() => _createMenu?.NotifyGlobalButtonDown(pt.X, pt.Y));
    }

    private static long Pack(PointPx p) => ((long)p.X << 32) | (uint)p.Y;
    private static PointPx Unpack(long v) => new((int)(v >> 32), (int)(v & 0xFFFFFFFF));

    private async void OnRightDragCompleted(PointPx start, PointPx end, int generation)
    {
        try
        {
            if (_disposed || generation != Volatile.Read(ref _rightDragGeneration)) return;
            _marqueeOverlay ??= new DesktopMarqueeOverlayWindow();
            _marqueeOverlay.UpdateRect(start, end);

            IReadOnlyList<string> enclosedPaths = [];
            if (Win32Interop.AreDesktopIconsVisible())
            {
                var rectPx = DesktopIconEnumerator.NormalizePhysicalRect(start, end);
                var rawPaths = await DesktopIconEnumerator.QueryFileSystemPathsInRectAsync(rectPx);
                if (_disposed || generation != Volatile.Read(ref _rightDragGeneration)) return;

                if (rawPaths.Count > 0)
                {
                    var alreadyInFences = new HashSet<string>(
                        Settings.Fences
                            .Where(f => f.Kind == FenceKind.Custom)
                            .SelectMany(f => FenceItemHelper.EnumerateAllEntries(f.Items))
                            .Select(i => i.TargetPath),
                        StringComparer.OrdinalIgnoreCase);

                    enclosedPaths = rawPaths.Where(p => !alreadyInFences.Contains(p)).ToList();
                }
            }

            if (_disposed) return;
            CloseCreateMenu();
            var bounds = PhysicalDragToDip(start, end);
            var menu = new DesktopCreateMenuWindow(
                new Win32Interop.POINT { X = end.X, Y = end.Y },
                enclosedPaths.Count,
                (int)Math.Round(bounds.Width),
                (int)Math.Round(bounds.Height));
            _createMenu = menu;
            _hookService.ReportGlobalButtonDown = true;
            menu.Resolved += selection =>
            {
                if (ReferenceEquals(_createMenu, menu))
                {
                    _createMenu = null;
                    _hookService.ReportGlobalButtonDown = false;
                }

                HideMarquee();
                if (selection is not { } chosen) return;

                var pathsToAdopt = chosen.IncludeEnclosedIcons ? enclosedPaths : null;
                // 等弹窗真正关闭、焦点归还后再创建（文件夹选择对话框需要前台）
                Application.Current?.Dispatcher.BeginInvoke(
                    () => CreateFenceAt(bounds, chosen.Kind, pathsToAdopt, chosen.Title),
                    DispatcherPriority.Background);
            };
            menu.Show();
        }
        catch
        {
            HideMarquee();
            CloseCreateMenu();
        }
    }

    private void HideMarquee()
    {
        _marqueeOverlay?.Hide();
    }

    private void CloseCreateMenu()
    {
        var menu = _createMenu;
        _createMenu = null;
        _hookService.ReportGlobalButtonDown = false;
        menu?.Dismiss();
    }

    /// <summary>
    /// 物理像素选框 → 围栏 DIP 坐标：位置沿用全局约定（÷ 主屏缩放，与 <see cref="Win32Interop.GetAllMonitorWorkAreasDip"/> 一致），
    /// 尺寸按起点所在显示器缩放换算，然后补足最小尺寸并夹紧到该显示器工作区。
    /// </summary>
    private static Rect PhysicalDragToDip(PointPx start, PointPx end)
    {
        var startPt = new Win32Interop.POINT { X = start.X, Y = start.Y };
        double primary = Math.Max(0.5, Win32Interop.GetPrimaryDpiScale());
        double monitor = Math.Max(0.5, Win32Interop.GetDpiScaleFromPoint(startPt));

        int x = Math.Min(start.X, end.X);
        int y = Math.Min(start.Y, end.Y);
        var raw = new Rect(x / primary, y / primary, Math.Abs(end.X - start.X) / monitor, Math.Abs(end.Y - start.Y) / monitor);

        return NormalizeOnMonitor(raw, startPt, primary, monitor);
    }

    public FenceData? CreateFenceAtCursor()
    {
        if (_disposed || !Win32Interop.GetCursorPos(out var cursor)) return null;
        double primary = Math.Max(0.5, Win32Interop.GetPrimaryDpiScale());
        double monitor = Math.Max(0.5, Win32Interop.GetDpiScaleFromPoint(cursor));
        var raw = new Rect(cursor.X / primary, cursor.Y / primary, 320, 260);
        return CreateFenceAt(NormalizeOnMonitor(raw, cursor, primary, monitor), FenceKind.Custom);
    }

    private static Rect NormalizeOnMonitor(Rect raw, Win32Interop.POINT point, double primary, double monitor)
    {
        var wa = Win32Interop.GetMonitorWorkAreaPhysicalFromPoint(point);
        var work = new Rect(wa.Left / primary, wa.Top / primary,
            Math.Max(1, (wa.Right - wa.Left) / monitor), Math.Max(1, (wa.Bottom - wa.Top) / monitor));

        return RightDragGeometry.NormalizeCreateBounds(raw, work);
    }

    /// <summary>
    /// 在指定 DIP 区域新建围栏。自定义围栏未提供 <paramref name="title"/> 时标题自动进入编辑态；文件夹传送门先选择文件夹（取消则不创建）。
    /// 只在 UI 线程调用；不移动、不复制、不删除任何用户文件。
    /// </summary>
    public FenceData? CreateFenceAt(Rect dipBounds, FenceKind kind, IReadOnlyList<string>? initialPaths = null, string? title = null)
    {
        switch (kind)
        {
            case FenceKind.Custom:
            {
                bool hasExplicitTitle = !string.IsNullOrWhiteSpace(title);
                string resolvedTitle = hasExplicitTitle ? title!.Trim() : "新围栏";
                var fence = CreateCustomFenceCore(resolvedTitle, dipBounds, initialPaths);
                if (!hasExplicitTitle && _windows.TryGetValue(fence.Id, out var window))
                    window.BeginRenameAfterCreate();
                return fence;
            }

            case FenceKind.FolderPortal:
            {
                var browser = new OpenFolderDialog { Title = "选择要实时映射为桌面传送门的文件夹" };
                if (browser.ShowDialog() != true || !Directory.Exists(browser.FolderName))
                    return null;
                string path = browser.FolderName;
                string folderName = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
                string resolvedTitle = !string.IsNullOrWhiteSpace(title)
                    ? title.Trim()
                    : (string.IsNullOrWhiteSpace(folderName) ? path : folderName);
                return CreateFolderPortal(resolvedTitle, path, dipBounds);
            }

            case FenceKind.Memo:
                return CreateMemoFence(
                    title: string.IsNullOrWhiteSpace(title) ? null : title.Trim(),
                    bounds: dipBounds);

            case FenceKind.Clock:
            default:
                return null;
        }
    }

    private static void ApplyRequestedBounds(FenceData fence, Rect? bounds)
    {
        if (bounds is not { } b || b.Width <= 0 || b.Height <= 0) return;
        fence.Left = b.X;
        fence.Top = b.Y;
        fence.Width = b.Width;
        fence.Height = b.Height;
    }

    private void DisposeRightDragUi()
    {
        _createMenu?.Close();
        _createMenu = null;
        _marqueeOverlay?.Close();
        _marqueeOverlay = null;
    }
}
