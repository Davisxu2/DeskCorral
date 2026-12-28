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

public partial class FenceWindow
{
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
                if (Data.MemoMode == MemoMode.Checklist)
                {
                    var sync = new MenuItem { Header = "待办同步设置…" };
                    sync.Click += (_, _) => _manager.OpenTodoSyncSettings(Data);
                    menu.Items.Add(sync);
                }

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
}
