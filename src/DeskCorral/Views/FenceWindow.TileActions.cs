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
    private void SelectTile(FenceItemTileViewModel? target)
    {
        if (ReferenceEquals(_selectedTile, target)) return;

        if (_selectedTile != null)
        {
            _selectedTile.IsSelected = false;
        }

        _selectedTile = target;
        if (_selectedTile != null)
        {
            _selectedTile.IsSelected = true;
        }

        if (_isInitialized)
        {
            ApplyVisualStyle(animate: true);
        }
    }

    private void ClearSelection() => SelectTile(null);

    private void OnContentAreaMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        ClearSelection();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (TitleEditBox.Visibility == Visibility.Visible) return;

        // 备忘录专属快捷键在隧道阶段拦截，防止被内部 TextBox 吞掉
        if (Data.Kind == FenceKind.Memo)
        {
            if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                ToggleMemoSearchBar(true);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.T &&
                (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == (ModifierKeys.Control | ModifierKeys.Shift) &&
                Data.MemoMode == MemoMode.PlainText)
            {
                InsertMemoTimestamp();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Escape && _memoView?.IsSearchBarVisible == true)
            {
                ToggleMemoSearchBar(false);
                e.Handled = true;
            }
        }
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (TitleEditBox.Visibility == Visibility.Visible) return;

        // Ctrl + F 快速展开围栏/备忘录内搜索
        if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control &&
            Data.Kind is FenceKind.Custom or FenceKind.FolderPortal or FenceKind.Memo)
        {
            ToggleSearchBar(true);
            e.Handled = true;
            return;
        }

        // Ctrl + Shift + T 在备忘录纯文本光标处插入时间戳
        if (e.Key == Key.T &&
            (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == (ModifierKeys.Control | ModifierKeys.Shift) &&
            Data.Kind == FenceKind.Memo &&
            Data.MemoMode == MemoMode.PlainText)
        {
            InsertMemoTimestamp();
            e.Handled = true;
            return;
        }

        // 备忘录内搜索栏打开时按 Esc 收起
        if (e.Key == Key.Escape && Data.Kind == FenceKind.Memo && _memoView?.IsSearchBarVisible == true)
        {
            ToggleMemoSearchBar(false);
            e.Handled = true;
            return;
        }

        if (Keyboard.FocusedElement is TextBox) return;

        // Peek 模式下按 Esc 立即沉回桌面底层
        if (e.Key == Key.Escape && _isPeekTopmost)
        {
            if (_itemsView?.IsSearchBarVisible == true)
            {
                ToggleSearchBar(false);
            }
            else
            {
                _manager.ExitPeekMode();
            }
            e.Handled = true;
            return;
        }

        // Backspace / Alt+Left 在子组或传送门子目录内返回上一级
        bool hasParentLevel = (Data.Kind == FenceKind.Custom && _currentGroupPathIds.Count > 0) ||
                              (Data.Kind == FenceKind.FolderPortal && _portalNav.IsInSubfolder);
        if (hasParentLevel &&
            (e.Key == Key.Back ||
             (e.Key == Key.Left && (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt)))
        {
            NavigateUpOneLevel();
            e.Handled = true;
            return;
        }

        // F2 快捷重命名：自定义围栏有选中项时重命名图标或子组名，否则重命名围栏标题
        if (e.Key == Key.F2 && Data.Kind != FenceKind.Clock)
        {
            if (_selectedTile != null && Data.Kind == FenceKind.Custom)
            {
                PromptRenameItem(_selectedTile.Model);
            }
            else
            {
                BeginInlineRename();
            }
            e.Handled = true;
            return;
        }

        if (Data.Kind is FenceKind.Clock or FenceKind.Memo or FenceKind.Agenda) return;

        if (e.Key == Key.Escape && hasParentLevel && _selectedTile == null)
        {
            NavigateUpOneLevel();
            e.Handled = true;
            return;
        }

        if (_tiles.Count == 0) return;

        int selectedIdx = _selectedTile != null ? _tiles.IndexOf(_selectedTile) : -1;

        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            FenceItemTileViewModel next;
            if (selectedIdx < 0)
            {
                next = _tiles[0];
            }
            else if (e.Key is Key.Left or Key.Right)
            {
                next = _tiles[e.Key == Key.Left
                    ? Math.Max(0, selectedIdx - 1)
                    : Math.Min(_tiles.Count - 1, selectedIdx + 1)];
            }
            else
            {
                // 上下移动跨越分区标题，落到相邻图标行的同一列（列数不足时取行末）
                next = FindVerticalNeighborTile(_tiles[selectedIdx], e.Key == Key.Down) ?? _tiles[selectedIdx];
            }
            SelectTile(next);
            int rowIdx = FindRowIndexOfTile(next);
            if (rowIdx >= 0) _itemsView?.ScrollRowIntoView(rowIdx);
            e.Handled = true;
            return;
        }

        if (selectedIdx < 0) return;
        var selected = _tiles[selectedIdx];

        if (e.Key == Key.Enter)
        {
            TriggerLaunchFeedback(selected, null);
            LaunchItem(selected.Model);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && Data.Kind == FenceKind.Custom)
        {
            RemoveCustomItemWithConfirmation(selected.Model);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ClearSelection();
            e.Handled = true;
        }
    }

    private int FindRowIndexOfTile(FenceItemTileViewModel tile)
    {
        for (int i = 0; i < _tileRows.Count; i++)
        {
            if (_tileRows[i].Kind == FenceLayoutRowKind.Tiles && _tileRows[i].Tiles.Contains(tile))
                return i;
        }
        return -1;
    }

    private FenceItemTileViewModel? FindVerticalNeighborTile(FenceItemTileViewModel current, bool down)
    {
        int rowIdx = FindRowIndexOfTile(current);
        if (rowIdx < 0) return null;
        int col = Math.Max(0, _tileRows[rowIdx].Tiles.ToList().IndexOf(current));
        for (int i = rowIdx + (down ? 1 : -1); i >= 0 && i < _tileRows.Count; i += down ? 1 : -1)
        {
            var row = _tileRows[i];
            if (row.Kind == FenceLayoutRowKind.Tiles && row.Tiles.Count > 0)
                return row.Tiles[Math.Min(col, row.Tiles.Count - 1)];
        }
        return null;
    }

    private void PromptRenameItem(FenceItem item)
    {
        string title = item.IsGroup ? "重命名子组" : "重命名快捷入口";
        string prompt = item.IsGroup
            ? "输入新的子组名称："
            : "仅修改围栏内显示名称，不影响原文件：";
        var dlg = new InputDialog(title, prompt, item.DisplayName);
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.InputText))
        {
            item.DisplayName = dlg.InputText.Trim();
            RefreshItems();
            _manager.SaveContent();
        }
    }

    /// <summary>
    /// 新建内嵌子围栏（子组）：initialItemToMove 非空时就地收纳该条目；否则建在 parentGroup 分区内（null 为根目录）。
    /// </summary>
    private FenceItem? PromptCreateSubGroup(FenceItem? initialItemToMove = null, FenceItem? parentGroup = null)
    {
        if (Data.Kind != FenceKind.Custom) return null;

        List<FenceItem> chain;
        if (initialItemToMove != null)
        {
            var loc = FenceItemHelper.FindItemLocation(Data.Items, initialItemToMove.Id);
            if (loc == null) return null;
            chain = loc.Value.AncestorChain;
        }
        else if (parentGroup != null)
        {
            var loc = FenceItemHelper.FindItemLocation(Data.Items, parentGroup.Id);
            if (loc == null) return null;
            chain = [.. loc.Value.AncestorChain, loc.Value.Item];
        }
        else
        {
            chain = [];
        }

        if (chain.Count >= FenceItemHelper.MaxGroupDepth)
        {
            ConfirmDialog.ShowAlert($"子围栏最多支持 {FenceItemHelper.MaxGroupDepth} 层嵌套。", "无法新建子围栏");
            return null;
        }

        string title = initialItemToMove != null ? "新建子围栏并移入" : "新建子围栏";
        string prompt = chain.Count > 0
            ? $"在 “{chain[^1].DisplayName}” 中嵌套一个子围栏（仅调整分组，不改动磁盘文件）："
            : "在当前围栏中嵌套一个子围栏（仅调整分组，不改动磁盘文件）：";
        var dlg = new InputDialog(title, prompt, "新建子组");
        if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.InputText))
            return null;

        FenceItem? created;
        if (initialItemToMove != null)
        {
            created = FenceItemHelper.CreateGroupFromItems(Data.Items, [initialItemToMove.Id], dlg.InputText.Trim()).Group;
        }
        else
        {
            var targetList = parentGroup != null ? (parentGroup.Children ??= []) : Data.Items;
            created = FenceItemHelper.CreateGroup(targetList, dlg.InputText.Trim());
            if (parentGroup != null) parentGroup.IsCollapsed = false;
        }

        RefreshItems();
        _manager.SaveContent();
        PlayMicroBounce(1.012, 180);
        if (created != null) ScrollSectionIntoView(created.Id);
        return created;
    }

    /// <summary>列出整棵树中所有子组及其“父 › 子”路径名，用于“移入子围栏”菜单。</summary>
    private List<(FenceItem Group, string Label)> EnumerateGroupsWithPath()
    {
        var result = new List<(FenceItem, string)>();
        void Walk(List<FenceItem> list, string prefix)
        {
            foreach (var item in list)
            {
                if (item is not { IsGroup: true }) continue;
                string label = string.IsNullOrEmpty(prefix) ? item.DisplayName : $"{prefix} › {item.DisplayName}";
                result.Add((item, label));
                if (item.Children != null) Walk(item.Children, label);
            }
        }
        Walk(Data.Items, string.Empty);
        return result;
    }

    private void AddMoveIntoGroupMenu(ContextMenu menu, FenceItem item, bool allowCreateNew)
    {
        var candidates = EnumerateGroupsWithPath()
            .Where(g => FenceItemHelper.CanMoveIntoGroup(Data.Items, item.Id, g.Group.Id))
            .ToList();
        var loc = FenceItemHelper.FindItemLocation(Data.Items, item.Id);
        bool canCreateNested = allowCreateNew && loc != null && loc.Value.AncestorChain.Count < FenceItemHelper.MaxGroupDepth;
        if (candidates.Count == 0 && !canCreateNested) return;

        var moveMenu = new MenuItem { Header = "移入子围栏" };
        foreach (var (group, label) in candidates)
        {
            var capturedTarget = group;
            var mi = new MenuItem { Header = label };
            mi.Click += (_, _) =>
            {
                if (FenceItemHelper.MoveItemIntoGroup(Data.Items, item.Id, capturedTarget.Id))
                {
                    capturedTarget.IsCollapsed = false;
                    RefreshItems();
                    _manager.SaveContent();
                }
            };
            moveMenu.Items.Add(mi);
        }

        if (canCreateNested)
        {
            if (candidates.Count > 0)
                moveMenu.Items.Add(new Separator());
            var newAndMove = new MenuItem { Header = "新建子围栏并移入…" };
            newAndMove.Click += (_, _) => PromptCreateSubGroup(initialItemToMove: item);
            moveMenu.Items.Add(newAndMove);
        }
        menu.Items.Add(moveMenu);
    }

    // ───────────── 内嵌子围栏（分区）标题栏：单击折叠/展开、拖动整体移动、右键管理 ─────────────

    private void OnSectionHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: FenceRowViewModel { Group: { } group } }) return;
        e.Handled = true; // 不触发窗口拖动
        ClearSelection();
        _sectionDragCandidate = group;
        _sectionDragStartPoint = e.GetPosition(this);
    }

    private void OnSectionHeaderMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: FenceRowViewModel { Group: { } group } }) return;
        bool isClick = ReferenceEquals(_sectionDragCandidate, group);
        _sectionDragCandidate = null;
        if (!isClick) return;
        e.Handled = true;
        ToggleSectionCollapsed(group);
    }

    private void OnSectionHeaderMouseMove(object sender, MouseEventArgs e)
    {
        var group = _sectionDragCandidate;
        if (group == null || e.LeftButton != MouseButtonState.Pressed || Data.Kind != FenceKind.Custom)
            return;

        Point current = e.GetPosition(this);
        if (Math.Abs(current.X - _sectionDragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _sectionDragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        _sectionDragCandidate = null;
        var dataObj = new DataObject();
        dataObj.SetData(InternalDragFormat, $"{Data.Id}|{group.Id}");
        _isDraggingOutItem = true;
        try
        {
            DragDrop.DoDragDrop(this, dataObj, DragDropEffects.Move);
        }
        finally
        {
            _isDraggingOutItem = false;
        }
    }

    private void OnSectionHeaderMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: FenceRowViewModel { Group: { } group } }) return;
        e.Handled = true;
        ClearSelection();
        ShowItemContextMenu(group);
    }

    /// <summary>
    /// 围栏内右键画框仅在自定义围栏、未处于搜索过滤（避免框住的是过滤结果而非真实层级）且无隐私遮罩时启用。
    /// </summary>
    private bool CanStartItemsMarquee() =>
        Data.Kind == FenceKind.Custom &&
        !_isPrivacyMasked &&
        string.IsNullOrWhiteSpace(_activeSearchQuery);

    private void OnItemsMarqueeCompleted(ItemsMarqueeResult result)
    {
        if (!CanStartItemsMarquee() || _itemsView == null)
        {
            _itemsView?.ClearMarqueeVisual();
            return;
        }

        double usableWidth = GetItemsCanvasUsableWidth();
        var bounds = CanvasSubFenceGeometry.NormalizeCreateBounds(result.CanvasRect, usableWidth);
        var rootItemIds = new HashSet<string>(
            Data.Items.Where(i => i != null && !i.IsGroup).Select(i => i.Id),
            StringComparer.Ordinal);
        var enclosedRootIds = result.EnclosedRootTiles
            .Select(t => t.Model.Id)
            .Where(id => rootItemIds.Contains(id))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        _activeSubFenceCreatePopover?.Dismiss();
        var anchor = new Win32Interop.POINT
        {
            X = (int)Math.Round(result.ReleaseScreenPhysical.X),
            Y = (int)Math.Round(result.ReleaseScreenPhysical.Y)
        };
        var popover = DesktopCreateMenuWindow.ForSubFence(
            anchor,
            (int)Math.Round(bounds.Width),
            (int)Math.Round(bounds.Height),
            enclosedRootIds.Count,
            owner: null);
        _activeSubFenceCreatePopover = popover;
        popover.Resolved += selection =>
        {
            if (ReferenceEquals(_activeSubFenceCreatePopover, popover))
                _activeSubFenceCreatePopover = null;

            _itemsView?.ClearMarqueeVisual();
            if (selection is not { } chosen || _allowClose || Data.Kind != FenceKind.Custom)
                return;

            CreateCanvasSubFence(bounds, chosen.Title, chosen.IncludeEnclosedIcons ? enclosedRootIds : []);
        };
        popover.Show();
    }

    private void CreateCanvasSubFence(Rect bounds, string title, IReadOnlyList<string> enclosedRootIds)
    {
        if (Data.Kind != FenceKind.Custom) return;

        var newGroup = new FenceItem
        {
            Kind = FenceItemKind.Group,
            DisplayName = string.IsNullOrWhiteSpace(title) ? "新子围栏" : title.Trim(),
            CanvasLeft = bounds.X,
            CanvasTop = bounds.Y,
            CanvasWidth = bounds.Width,
            CanvasHeight = bounds.Height,
            Children = []
        };

        if (enclosedRootIds.Count > 0)
        {
            var selectedSet = new HashSet<string>(enclosedRootIds, StringComparer.Ordinal);
            for (int i = 0; i < Data.Items.Count; i++)
            {
                var candidate = Data.Items[i];
                if (candidate != null && !candidate.IsGroup && selectedSet.Contains(candidate.Id))
                {
                    Data.Items.RemoveAt(i--);
                    newGroup.Children.Add(candidate);
                }
            }
        }

        Data.Items.Add(newGroup);
        RefreshItems();
        _manager.SaveContent();
        PlayMicroBounce(1.012, 180);
    }

    private void OnSubFenceActivated(CanvasSubFenceViewModel vm)
    {
        vm.ZIndex = ++_canvasSubFenceZCounter;
    }

    private void OnSubFenceLayoutCommitted(CanvasSubFenceViewModel vm)
    {
        UpdateCanvasSpacerIfNeeded();
        _itemsView?.QueueVisibleTiles();
        _manager.SaveContent();
    }

    private void OnSubFenceRenamed(CanvasSubFenceViewModel vm, string newName)
    {
        vm.Title = newName;
        _manager.SaveContent();
    }

    private void OnSubFenceCollapseToggled(CanvasSubFenceViewModel vm)
    {
        vm.IsCollapsed = !vm.IsCollapsed;
        UpdateCanvasSpacerIfNeeded();
        _manager.SaveContent();
    }

    private void OnSubFenceContextMenuRequested(CanvasSubFenceViewModel vm)
    {
        ClearSelection();
        ShowItemContextMenu(vm.Group);
    }

    private void UpdateCanvasSpacerIfNeeded()
    {
        if (_canvasSubFences.Count == 0 || _itemsView == null) return;
        double required = CanvasSubFenceGeometry.ComputeRequiredHeight(
            _canvasSubFences.Select(c => new Rect(c.Left, c.Top, c.Width, c.DisplayHeight)));
        double nextSpacer = Math.Max(0, Math.Ceiling(required - _cachedNonSpacerHeight));

        var existingSpacer = _tileRows.Count > 0 && _tileRows[^1].Kind == FenceLayoutRowKind.CanvasSpacer
            ? _tileRows[^1]
            : null;
        if (existingSpacer != null && nextSpacer > 0)
        {
            existingSpacer.SpacerHeight = nextSpacer;
            _lastCanvasSpacerHeight = nextSpacer;
            return;
        }

        if ((existingSpacer == null) != (nextSpacer <= 0) || Math.Abs(nextSpacer - _lastCanvasSpacerHeight) > 4.0)
        {
            RebuildTileRows(force: true);
        }
    }

    private void RemoveCustomItemWithConfirmation(FenceItem item)
    {
        if (Data.Kind != FenceKind.Custom) return;

        if (item.IsGroup)
        {
            int count = FenceItemHelper.CountDescendantEntries(item);
            if (count > 0)
            {
                bool confirmed = ConfirmDialog.Confirm(
                    $"确定移除子组 “{item.DisplayName}” 吗？\n该子组内含 {count} 个快捷入口，移除后仅从围栏配置清除，绝不会删除您的原始文件。",
                    "移除虚拟子组");
                if (!confirmed) return;
            }
        }

        var located = FenceItemHelper.FindItemLocation(Data.Items, item.Id);
        if (located != null)
        {
            located.Value.ParentList.Remove(located.Value.Item);
            RefreshItems();
            _manager.SaveContent();
        }
    }

    private void MoveItemOutToParentLevel(FenceItem item)
    {
        if (Data.Kind != FenceKind.Custom) return;
        var loc = FenceItemHelper.FindItemLocation(Data.Items, item.Id);
        if (loc == null || loc.Value.AncestorChain.Count == 0) return;

        var chain = loc.Value.AncestorChain;
        string? parentGroupId = chain.Count >= 2 ? chain[^2].Id : null;
        if (FenceItemHelper.MoveItemToTargetLevel(Data.Items, item.Id, parentGroupId))
        {
            RefreshItems();
            _manager.SaveContent();
            PlayMicroBounce(1.01, 170);
        }
    }

    private void OnItemMouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not FenceItemTileViewModel tile)
            return;

        if (!tile.IsPressed && !tile.IsLaunching)
        {
            // 悬停采用轻盈 2.5px 垂直上浮，不做图标缩放，避免逐帧重采样与 ClearType 文字模糊
            AnimateTileMotion(fe, targetScale: 1.0, targetOffsetY: -2.5, durationMs: 115, bouncy: false);
        }
    }

    private void OnItemMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not FenceItemTileViewModel tile)
            return;

        e.Handled = true;
        SelectTile(tile);
        tile.IsPressed = true;
        AnimateTileMotion(fe, targetScale: 0.87, targetOffsetY: 1.5, durationMs: 70, bouncy: false);

        _mouseDownTile = tile;
        _mouseDownPoint = e.GetPosition(this);

        if (e.ClickCount == 2)
        {
            _dragCandidateItem = null;
            _mouseDownTile = null;
            tile.IsPressed = false;
            if (!_manager.Settings.SingleClickToOpen)
            {
                TriggerLaunchFeedback(tile, fe);
                LaunchItem(tile.Model);
            }
            return;
        }

        if (Data.Kind is FenceKind.Custom or FenceKind.FolderPortal)
        {
            _itemDragStartPoint = _mouseDownPoint;
            _dragCandidateItem = tile.Model;
        }
    }

    private void OnItemMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not FenceItemTileViewModel tile)
            return;

        bool wasDownOnSameTile = _mouseDownTile == tile;
        Point downPt = _mouseDownPoint;
        _mouseDownTile = null;
        _dragCandidateItem = null;

        if (tile.IsPressed)
        {
            tile.IsPressed = false;
            bool over = fe.IsMouseOver;
            AnimateTileMotion(fe, targetScale: 1.0, targetOffsetY: over ? -2.5 : 0.0, durationMs: 150, bouncy: true);
        }

        if (_manager.Settings.SingleClickToOpen &&
            wasDownOnSameTile &&
            fe.IsMouseOver &&
            (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == ModifierKeys.None)
        {
            Point upPt = e.GetPosition(this);
            if (Math.Abs(upPt.X - downPt.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(upPt.Y - downPt.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                TriggerLaunchFeedback(tile, fe);
                LaunchItem(tile.Model);
            }
        }
    }

    private void OnItemMouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not FenceItemTileViewModel tile)
            return;

        if (tile.IsPressed)
        {
            tile.IsPressed = false;
        }
        if (!tile.IsLaunching)
        {
            AnimateTileMotion(fe, targetScale: 1.0, targetOffsetY: 0.0, durationMs: 100, bouncy: false);
        }
    }

    private static (ScaleTransform Scale, TranslateTransform Translate) EnsureMutableTileTransforms(FrameworkElement fe)
    {
        if (fe.RenderTransform is TransformGroup group &&
            !group.IsFrozen &&
            group.Children.Count == 2 &&
            group.Children[0] is ScaleTransform s && !s.IsFrozen &&
            group.Children[1] is TranslateTransform t && !t.IsFrozen)
        {
            return (s, t);
        }

        var scale = new ScaleTransform(1.0, 1.0);
        var translate = new TranslateTransform(0.0, 0.0);
        var newGroup = new TransformGroup();
        newGroup.Children.Add(scale);
        newGroup.Children.Add(translate);
        fe.RenderTransform = newGroup;
        return (scale, translate);
    }

    private void AnimateTileMotion(FrameworkElement fe, double targetScale, double targetOffsetY, int durationMs, bool bouncy)
    {
        int renderTier = GetCurrentRenderTier();
        if (!RenderPerformancePolicy.ShouldAnimateHoverTransition(renderTier))
        {
            // 纯软件渲染（Tier 0）跳过瓦片位移动效，避免 CPU 软光栅化掉帧；原生 Style.Trigger 仍提供瞬时高亮
            if (fe.RenderTransform is TransformGroup existingGroup && !existingGroup.IsFrozen)
            {
                foreach (var child in existingGroup.Children)
                {
                    if (child is ScaleTransform st && !st.IsFrozen)
                    {
                        st.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                        st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                        st.ScaleX = 1.0;
                        st.ScaleY = 1.0;
                    }
                    else if (child is TranslateTransform tt && !tt.IsFrozen)
                    {
                        tt.BeginAnimation(TranslateTransform.YProperty, null);
                        tt.Y = 0.0;
                    }
                }
            }
            return;
        }

        var (scale, translate) = EnsureMutableTileTransforms(fe);
        IEasingFunction ease = bouncy ? SpringMedium : EaseOutCubic;

        var dur = TimeSpan.FromMilliseconds(durationMs);
        int fps = GetTargetAnimationFps();

        // 仅在缩放值实际变化时创建 Scale 动画：悬停态仅保留单个 TranslateY 时钟，动画负载降低 67%
        if (Math.Abs(scale.ScaleX - targetScale) > 0.001)
        {
            AnimateDouble(scale, ScaleTransform.ScaleXProperty, targetScale, dur, ease, desiredFrameRate: fps);
        }
        if (Math.Abs(scale.ScaleY - targetScale) > 0.001)
        {
            AnimateDouble(scale, ScaleTransform.ScaleYProperty, targetScale, dur, ease, desiredFrameRate: fps);
        }
        if (Math.Abs(translate.Y - targetOffsetY) > 0.01)
        {
            AnimateDouble(translate, TranslateTransform.YProperty, targetOffsetY, dur, ease, desiredFrameRate: fps);
        }
    }

    private void AnimateTileScale(FrameworkElement fe, double targetScale, int durationMs)
    {
        AnimateTileMotion(fe, targetScale, targetOffsetY: 0.0, durationMs: durationMs, bouncy: false);
    }

    private async void TriggerLaunchFeedback(FenceItemTileViewModel tile, FrameworkElement? fe)
    {
        tile.IsLaunching = true;
        PlayBadgeTwinkle();

        if (fe != null && !Motion.IsReduced)
        {
            var (scale, translate) = EnsureMutableTileTransforms(fe);

            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            translate.BeginAnimation(TranslateTransform.YProperty, null);
            scale.ScaleX = 1.0;
            scale.ScaleY = 1.0;
            translate.Y = 0.0;

            int fps = GetTargetAnimationFps();
            var scaleHop = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            scaleHop.KeyFrames.Add(new EasingDoubleKeyFrame(0.84, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(55))));
            scaleHop.KeyFrames.Add(new EasingDoubleKeyFrame(1.22, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(165)), SpringBouncy));
            scaleHop.KeyFrames.Add(new EasingDoubleKeyFrame(0.96, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(265)), EaseInOutCubic));
            scaleHop.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(350)), EaseOutCubic));
            Timeline.SetDesiredFrameRate(scaleHop, fps);

            var liftHop = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            liftHop.KeyFrames.Add(new EasingDoubleKeyFrame(2.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(55))));
            liftHop.KeyFrames.Add(new EasingDoubleKeyFrame(-12.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(165)), EaseOutCubic));
            liftHop.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(350)), LaunchBounce));
            Timeline.SetDesiredFrameRate(liftHop, fps);

            scale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleHop);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleHop);
            translate.BeginAnimation(TranslateTransform.YProperty, liftHop);
        }

        await Task.Delay(360);
        tile.IsLaunching = false;
    }

    private void OnItemMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragCandidateItem == null || e.LeftButton != MouseButtonState.Pressed ||
            Data.Kind is not (FenceKind.Custom or FenceKind.FolderPortal))
            return;

        Point current = e.GetPosition(this);
        if (Math.Abs(current.X - _itemDragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _itemDragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        if (sender is FrameworkElement fe && fe.DataContext is FenceItemTileViewModel tile)
        {
            tile.IsPressed = false;
            AnimateTileScale(fe, 1.0, durationMs: 90);
        }

        var itemToDrag = _dragCandidateItem;
        _dragCandidateItem = null;
        _mouseDownTile = null;

        var dataObj = new DataObject();
        bool hasFileDrop = !itemToDrag.IsGroup &&
                           !string.IsNullOrWhiteSpace(itemToDrag.TargetPath) &&
                           (File.Exists(itemToDrag.TargetPath) || Directory.Exists(itemToDrag.TargetPath));
        if (hasFileDrop)
        {
            dataObj.SetFileDropList([itemToDrag.TargetPath]);
        }

        DragDropEffects allowedEffects;
        if (Data.Kind == FenceKind.Custom)
        {
            dataObj.SetData(InternalDragFormat, $"{Data.Id}|{itemToDrag.Id}");
            allowedEffects = DragDropEffects.Move | DragDropEffects.Copy;
        }
        else
        {
            if (!hasFileDrop)
                return;
            allowedEffects = DragDropEffects.Copy;
        }

        _isDraggingOutItem = true;
        try
        {
            DragDrop.DoDragDrop(this, dataObj, allowedEffects);
        }
        finally
        {
            _isDraggingOutItem = false;
        }
    }

    private void OnItemMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not FenceItemTileViewModel tile)
            return;

        e.Handled = true;
        SelectTile(tile);
        ShowItemContextMenu(tile.Model);
    }

    private void LaunchItem(FenceItem item)
    {
        if (item.IsGroup)
        {
            EnterSubGroup(item);
            return;
        }

        if (Data.Kind == FenceKind.FolderPortal &&
            (Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control)
        {
            if (item.IsDirectory)
            {
                EnterPortalSubfolder(item.DisplayName, item.TargetPath);
                return;
            }

            if (FolderPortalService.TryResolveDirectoryShortcut(item.TargetPath, out string resolvedDir))
            {
                EnterPortalSubfolder(item.DisplayName, resolvedDir);
                return;
            }
        }

        try
        {
            bool wasPeek = _isPeekTopmost;
            Win32Interop.OpenWithShell(item.TargetPath);
            if (wasPeek)
            {
                _manager.ExitPeekMode();
            }
        }
        catch (Exception ex)
        {
            ConfirmDialog.ShowAlert($"无法打开 \"{item.DisplayName}\"：\n{ex.Message}", "DeskCorral", isError: true);
        }
    }

    private void ShowItemContextMenu(FenceItem item)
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

        if (item.IsGroup && Data.Kind == FenceKind.Custom)
        {
            var groupLoc = FenceItemHelper.FindItemLocation(Data.Items, item.Id);
            int groupLevel = groupLoc?.AncestorChain.Count ?? 0;

            var toggleItem = new MenuItem { Header = item.IsCollapsed ? "展开子围栏" : "折叠子围栏" };
            toggleItem.Click += (_, _) => ToggleSectionCollapsed(item);
            menu.Items.Add(toggleItem);

            var renameGroupItem = new MenuItem { Header = "重命名子围栏…" };
            renameGroupItem.Click += (_, _) =>
            {
                if (!item.HasCanvasBounds || _itemsView?.BeginSubFenceInlineRename(item.Id, deferFocus: true) != true)
                    PromptRenameItem(item);
            };
            menu.Items.Add(renameGroupItem);

            if (!item.HasCanvasBounds)
            {
                if (groupLevel + 1 < FenceItemHelper.MaxGroupDepth)
                {
                    var nestedItem = new MenuItem { Header = "在其中新建子围栏…" };
                    nestedItem.Click += (_, _) => PromptCreateSubGroup(parentGroup: item);
                    menu.Items.Add(nestedItem);
                }

                AddMoveIntoGroupMenu(menu, item, allowCreateNew: false);

                if (groupLevel > 0)
                {
                    var moveUpItem = new MenuItem { Header = "移出到上一级" };
                    moveUpItem.Click += (_, _) => MoveItemOutToParentLevel(item);
                    menu.Items.Add(moveUpItem);
                }
            }

            menu.Items.Add(new Separator());

            var ungroupItem = new MenuItem { Header = "解散子围栏（图标回到上一级）" };
            ungroupItem.Click += (_, _) =>
            {
                var loc = FenceItemHelper.FindItemLocation(Data.Items, item.Id);
                if (loc != null && FenceItemHelper.Ungroup(loc.Value.ParentList, item.Id))
                {
                    RefreshItems();
                    _manager.SaveContent();
                    PlayMicroBounce(1.012, 180);
                }
            };
            menu.Items.Add(ungroupItem);

            var removeGroupItem = new MenuItem { Header = "移除子围栏（不删除原文件）" };
            removeGroupItem.Click += (_, _) => RemoveCustomItemWithConfirmation(item);
            menu.Items.Add(removeGroupItem);

            menu.IsOpen = true;
            return;
        }

        string? portalResolvedDir = null;
        bool isPortalDirEntry = Data.Kind == FenceKind.FolderPortal &&
                                (item.IsDirectory || FolderPortalService.TryResolveDirectoryShortcut(item.TargetPath, out portalResolvedDir));
        if (isPortalDirEntry)
        {
            string targetSubDir = item.IsDirectory ? item.TargetPath : (portalResolvedDir ?? item.TargetPath);
            var openInlineItem = new MenuItem { Header = "在围栏内打开" };
            openInlineItem.Click += (_, _) => EnterPortalSubfolder(item.DisplayName, targetSubDir);
            menu.Items.Add(openInlineItem);

            var openExplorerItem = new MenuItem { Header = "在新窗口中打开 (Explorer)" };
            openExplorerItem.Click += (_, _) =>
            {
                try
                {
                    Win32Interop.OpenWithShell(item.TargetPath);
                }
                catch (Exception ex)
                {
                    ConfirmDialog.ShowAlert($"无法打开 \"{item.DisplayName}\"：\n{ex.Message}", "DeskCorral", isError: true);
                }
            };
            menu.Items.Add(openExplorerItem);
        }
        else
        {
            var openItem = new MenuItem { Header = "打开" };
            openItem.Click += (_, _) => LaunchItem(item);
            menu.Items.Add(openItem);
        }

        bool isLocalPath = File.Exists(item.TargetPath) || Directory.Exists(item.TargetPath);
        if (isLocalPath)
        {
            var revealItem = new MenuItem { Header = "打开文件所在位置" };
            revealItem.Click += (_, _) => Win32Interop.RevealInExplorer(item.TargetPath);
            menu.Items.Add(revealItem);

            var copyPathItem = new MenuItem { Header = "复制完整路径" };
            copyPathItem.Click += (_, _) => TryCopyTextToClipboard(item.TargetPath);
            menu.Items.Add(copyPathItem);

            var propsItem = new MenuItem { Header = "属性…" };
            propsItem.Click += (_, _) => Win32Interop.ShowPropertiesDialog(item.TargetPath);
            menu.Items.Add(propsItem);
        }
        else if (FenceItemHelper.IsWebUrl(item.TargetPath))
        {
            var copyUrlItem = new MenuItem { Header = "复制链接" };
            copyUrlItem.Click += (_, _) => TryCopyTextToClipboard(item.TargetPath);
            menu.Items.Add(copyUrlItem);
        }

        if (Data.Kind == FenceKind.Custom)
        {
            menu.Items.Add(new Separator());

            // 移入子围栏 / 新建子围栏并移入
            AddMoveIntoGroupMenu(menu, item, allowCreateNew: true);

            if (FenceItemHelper.FindItemLocation(Data.Items, item.Id) is { AncestorChain.Count: > 0 })
            {
                var moveUpItem = new MenuItem { Header = "移出到上一级" };
                moveUpItem.Click += (_, _) => MoveItemOutToParentLevel(item);
                menu.Items.Add(moveUpItem);
            }

            var renameItem = new MenuItem { Header = "重命名显示名称…" };
            renameItem.Click += (_, _) => PromptRenameItem(item);
            menu.Items.Add(renameItem);

            var removeItem = new MenuItem { Header = "从围栏移除（不删除原文件）" };
            removeItem.Click += (_, _) => RemoveCustomItemWithConfirmation(item);
            menu.Items.Add(removeItem);
        }

        menu.IsOpen = true;
    }
}
