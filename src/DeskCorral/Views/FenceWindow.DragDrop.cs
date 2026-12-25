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
    private void ApplySortOption(FenceSortMode mode, bool descending)
    {
        if (Data.Kind == FenceKind.FolderPortal && mode == FenceSortMode.Manual)
            mode = FenceSortMode.Name;

        // 自定义围栏从自动排序切回手动时，以当前层视觉顺序作为新的手动排位，避免顺序“跳回”
        if (Data.Kind == FenceKind.Custom && mode == FenceSortMode.Manual && Data.SortMode != FenceSortMode.Manual)
        {
            MaterializeDisplayOrderAsManual();
        }

        bool prevWatchMetadata = Data.Kind == FenceKind.FolderPortal &&
                                 FolderPortalService.ShouldWatchMetadataChanges(Data.SortMode);
        Data.SortMode = mode;
        Data.SortDescending = mode != FenceSortMode.Manual && descending;
        if (Data.Kind == FenceKind.FolderPortal &&
            FolderPortalService.ShouldWatchMetadataChanges(Data.SortMode) != prevWatchMetadata)
        {
            SetupPortalWatcher();
        }
        RefreshItems();
        _manager.SaveContent();
    }

    private static void TryCopyTextToClipboard(string text)
    {
        try
        {
            Clipboard.SetText(text);
        }
        catch
        {
            // 剪贴板短暂被占用时静默忽略
        }
    }

    private bool IsSameFenceInternalDrag(IDataObject data, out string draggedItemId)
    {
        draggedItemId = string.Empty;
        if (Data.Kind != FenceKind.Custom ||
            !data.GetDataPresent(InternalDragFormat) ||
            data.GetData(InternalDragFormat) is not string payload)
        {
            return false;
        }

        var parts = payload.Split('|', 2);
        if (parts.Length == 2 && parts[0] == Data.Id)
        {
            draggedItemId = parts[1];
            return true;
        }
        return false;
    }

    private void ClearDropTargetHighlight()
    {
        if (_dropTargetTile != null)
        {
            _dropTargetTile.IsDropTarget = false;
            _dropTargetTile = null;
        }
        if (_dropTargetRow != null)
        {
            _dropTargetRow.IsDropTarget = false;
            _dropTargetRow = null;
        }
        foreach (var card in _canvasSubFences)
        {
            card.IsDropTarget = false;
        }
    }

    /// <summary>
    /// 拖放落点：命中的图标（可空）与所在行/画布子围栏；Section 为落点所属的内嵌子围栏（根目录为 null）。
    /// </summary>
    private (FenceItemTileViewModel? Tile, FenceItem? Section) HitTestDropTarget(DragEventArgs e)
    {
        if (_itemsView == null || Data.Kind != FenceKind.Custom) return (null, null);
        DependencyObject? hit = _itemsView.InputHitTest(e.GetPosition(_itemsView)) as DependencyObject;
        FenceItemTileViewModel? tile = null;
        while (hit != null && !ReferenceEquals(hit, _itemsView))
        {
            if (hit is FrameworkElement fe)
            {
                if (tile == null && fe.DataContext is FenceItemTileViewModel t)
                    tile = t;
                else if (fe.DataContext is FenceRowViewModel row)
                    return (tile, row.Group);
                else if (fe.DataContext is CanvasSubFenceViewModel canvasCard)
                    return (tile, canvasCard.Group);
            }
            hit = VisualTreeHelper.GetParent(hit);
        }
        return (tile, null);
    }

    private void HighlightSectionDropTarget(FenceItem? section)
    {
        foreach (var card in _canvasSubFences)
        {
            card.IsDropTarget = section != null && ReferenceEquals(card.Group, section);
        }

        if (section == null)
        {
            if (_dropTargetRow != null)
            {
                _dropTargetRow.IsDropTarget = false;
                _dropTargetRow = null;
            }
            return;
        }

        var header = _tileRows.FirstOrDefault(r => r.Kind == FenceLayoutRowKind.SectionHeader && ReferenceEquals(r.Group, section));
        if (ReferenceEquals(header, _dropTargetRow)) return;
        if (_dropTargetRow != null) _dropTargetRow.IsDropTarget = false;
        _dropTargetRow = header;
        if (_dropTargetRow != null) _dropTargetRow.IsDropTarget = true;
    }

    private void HighlightTileDropTarget(FenceItemTileViewModel? tile)
    {
        if (ReferenceEquals(_dropTargetTile, tile)) return;
        if (_dropTargetTile != null) _dropTargetTile.IsDropTarget = false;
        _dropTargetTile = tile;
        if (_dropTargetTile != null) _dropTargetTile.IsDropTarget = true;
    }

    /// <summary>同围栏拖动：落在图标上 → 排到该图标之前；落在分区空白/标题 → 移入该分区；落在根目录空白 → 移到根目录末尾。</summary>
    private bool CanDropInternal(string draggedId, FenceItemTileViewModel? tile, FenceItem? section)
    {
        bool searching = !string.IsNullOrWhiteSpace(_activeSearchQuery);
        if (tile != null)
        {
            if (searching) return false;
            var dst = FenceItemHelper.FindItemLocation(Data.Items, tile.Model.Id);
            var src = FenceItemHelper.FindItemLocation(Data.Items, draggedId);
            if (dst == null || src == null) return false;
            if (src.Value.Item.IsGroup)
            {
                return !dst.Value.AncestorChain.Any(a => a.HasCanvasBounds || string.Equals(a.Id, draggedId, StringComparison.Ordinal)) &&
                       dst.Value.AncestorChain.Count + FenceItemHelper.GetSubtreeGroupDepth(src.Value.Item) <= FenceItemHelper.MaxGroupDepth;
            }
            return true;
        }

        if (section != null)
            return FenceItemHelper.CanMoveIntoGroup(Data.Items, draggedId, section.Id);

        return !searching;
    }

    private bool ApplyInternalDrop(string draggedId, FenceItemTileViewModel? tile, FenceItem? section)
    {
        if (tile != null)
        {
            if (string.IsNullOrWhiteSpace(_activeSearchQuery) && Data.SortMode != FenceSortMode.Manual)
            {
                MaterializeDisplayOrderAsManual();
                Data.SortMode = FenceSortMode.Manual;
                Data.SortDescending = false;
            }
            return FenceItemHelper.MoveItemToPositionOf(Data.Items, draggedId, tile.Model.Id);
        }

        if (section != null)
        {
            if (!FenceItemHelper.MoveItemIntoGroup(Data.Items, draggedId, section.Id)) return false;
            section.IsCollapsed = false;
            return true;
        }

        if (!string.IsNullOrWhiteSpace(_activeSearchQuery)) return false;
        var loc = FenceItemHelper.FindItemLocation(Data.Items, draggedId);
        if (loc == null) return false;
        if (loc.Value.AncestorChain.Count > 0)
            return FenceItemHelper.MoveItemToTargetLevel(Data.Items, draggedId, null);

        if (Data.SortMode != FenceSortMode.Manual)
        {
            MaterializeDisplayOrderAsManual();
            Data.SortMode = FenceSortMode.Manual;
            Data.SortDescending = false;
        }
        return FenceItemHelper.ReorderItem(Data.Items, draggedId, Data.Items.Count - 1);
    }

    private FenceItemTileViewModel? HitTestTileAtPoint(Point pt)
    {
        if (_itemsView == null) return null;
        DependencyObject? hit = _itemsView.InputHitTest(pt) as DependencyObject;
        while (hit != null && !ReferenceEquals(hit, _itemsView))
        {
            if (hit is FrameworkElement { DataContext: FenceItemTileViewModel tile })
                return tile;
            hit = VisualTreeHelper.GetParent(hit);
        }
        return null;
    }

    private int ResolveBreadcrumbDropLevel(DragEventArgs e)
    {
        if (_itemsView == null) return Math.Max(0, _currentGroupPathIds.Count - 1);
        var pt = e.GetPosition(_itemsView.BreadcrumbBarBorder);
        DependencyObject? hit = _itemsView.BreadcrumbBarBorder.InputHitTest(pt) as DependencyObject;
        while (hit != null && !ReferenceEquals(hit, _itemsView.BreadcrumbBarBorder))
        {
            if (hit is Button { Tag: int level })
                return Math.Clamp(level, 0, Math.Max(0, _currentGroupPathIds.Count - 1));
            hit = VisualTreeHelper.GetParent(hit);
        }
        return Math.Max(0, _currentGroupPathIds.Count - 1);
    }

    private void OnBreadcrumbDragOver(object sender, DragEventArgs e)
    {
        if (Data.Kind == FenceKind.Custom && _currentGroupPathIds.Count > 0 && IsSameFenceInternalDrag(e.Data, out _))
        {
            ClearDropTargetHighlight();
            _itemsView?.SetBreadcrumbDropHighlight(true);
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            return;
        }

        _itemsView?.SetBreadcrumbDropHighlight(false);
        // FolderPortal 或外部 FileDrop 滑过面包屑区域时透传给窗口级拖放逻辑，不显示禁止图标
        if (Data.Kind != FenceKind.FolderPortal)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
        }
    }

    private void OnBreadcrumbDragLeave(object sender, DragEventArgs e)
    {
        _itemsView?.SetBreadcrumbDropHighlight(false);
    }

    private void OnBreadcrumbDrop(object sender, DragEventArgs e)
    {
        _itemsView?.SetBreadcrumbDropHighlight(false);
        if (Data.Kind == FenceKind.FolderPortal || !IsSameFenceInternalDrag(e.Data, out string draggedId))
        {
            return;
        }

        _isDragHovering = false;
        ClearDropTargetHighlight();
        if (_itemsView != null)
        {
            _itemsView.DropOverlay.Visibility = Visibility.Collapsed;
        }
        ApplyVisualStyle(animate: true);
        e.Handled = true;

        if (_currentGroupPathIds.Count == 0)
            return;

        int targetLevel = ResolveBreadcrumbDropLevel(e);
        string? targetGroupId = targetLevel == 0 ? null : _currentGroupPathIds[targetLevel - 1];
        if (FenceItemHelper.MoveItemToTargetLevel(Data.Items, draggedId, targetGroupId))
        {
            RefreshItems();
            _manager.SaveContent();
            PlayMicroBounce(1.012, 180);
        }
    }

    private string GetDefaultDropOverlayText()
    {
        if (Data.Kind == FenceKind.FolderPortal)
        {
            if (_portalNav.IsInSubfolder)
            {
                string folderName = Path.GetFileName(CurrentPortalDirectory);
                if (!string.IsNullOrWhiteSpace(folderName))
                    return $"松开以复制到 “{folderName}”";
            }
            return "松开以复制到此文件夹";
        }

        if (_currentGroupPathIds.Count > 0)
        {
            var (_, chain) = ResolveCurrentCustomLevel();
            if (chain.Count > 0)
                return $"松开以添加到子组 “{chain[^1].DisplayName}”";
        }
        return "松开以添加到此围栏";
    }

    private void OnWindowDragEnter(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(FenceMemoView.ChecklistDragFormat))
            return;

        if (CanAcceptDrop(e.Data))
        {
            if ((IsEdgeDocked || Data.IsRolledUp) && !IsCurrentlyExpanded && !_isSuppressedByFullscreen)
            {
                _isPeeking = true;
                _outsidePollCount = 0;
                ApplyCollapseOrDockVisualState(isExpanded: true, animate: true);
                RefreshInteractionState();
                _peekCollapsePollTimer.Start();
            }

            bool isInternalReorder = IsSameFenceInternalDrag(e.Data, out _);
            _isDragHovering = true;
            ApplyVisualStyle(animate: true);
            if (_itemsView != null && !isInternalReorder)
            {
                _itemsView.DropOverlayText.Text = GetDefaultDropOverlayText();
                _itemsView.DropOverlay.Visibility = Visibility.Visible;
            }
            else if (_memoView != null && Data.Kind == FenceKind.Memo)
            {
                bool hasImages = e.Data.GetDataPresent(DataFormats.FileDrop) &&
                                 e.Data.GetData(DataFormats.FileDrop) is string[] dropFiles &&
                                 dropFiles.Any(MemoAttachmentService.IsSupportedImageFile);
                _memoView.ShowDropOverlay(true, hasImages
                    ? "松手将图片贴入备忘录（不改动原图）"
                    : (Data.MemoMode == MemoMode.Checklist ? "松手导入为待办事项" : "松手追加内容到备忘录"));
            }
            e.Effects = e.Data.GetDataPresent(InternalDragFormat) ? DragDropEffects.Move : DragDropEffects.Copy;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void OnWindowDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(FenceMemoView.ChecklistDragFormat))
            return;

        if (IsSameFenceInternalDrag(e.Data, out string draggedId))
        {
            var (target, section) = HitTestDropTarget(e);
            if (target != null && string.Equals(target.Model.Id, draggedId, StringComparison.Ordinal))
                target = null;
            if (section != null && string.Equals(section.Id, draggedId, StringComparison.Ordinal))
                section = FenceItemHelper.FindItemLocation(Data.Items, draggedId)?.AncestorChain.LastOrDefault();

            if (CanDropInternal(draggedId, target, section))
            {
                HighlightTileDropTarget(target);
                HighlightSectionDropTarget(target == null ? section : null);
                e.Effects = DragDropEffects.Move;
            }
            else
            {
                ClearDropTargetHighlight();
                e.Effects = DragDropEffects.None;
            }
            e.Handled = true;
            return;
        }

        if (!CanAcceptDrop(e.Data))
        {
            ClearDropTargetHighlight();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        // 外部文件、网址或跨围栏拖放时，悬停在内嵌子围栏上直接高亮其标题，松手放入其中
        if (Data.Kind == FenceKind.Custom)
        {
            var (_, hoverSection) = HitTestDropTarget(e);
            if (hoverSection is { HasCanvasBounds: true } &&
                e.Data.GetDataPresent(InternalDragFormat) &&
                e.Data.GetData(InternalDragFormat) is string crossPayload)
            {
                var parts = crossPayload.Split('|', 2);
                if (parts.Length == 2 && _manager.IsCustomItemGroup(parts[0], parts[1]))
                {
                    ClearDropTargetHighlight();
                    if (_itemsView != null) _itemsView.DropOverlay.Visibility = Visibility.Collapsed;
                    e.Effects = DragDropEffects.None;
                    e.Handled = true;
                    return;
                }
            }

            HighlightTileDropTarget(null);
            HighlightSectionDropTarget(hoverSection);

            if (_itemsView != null)
            {
                if (hoverSection != null)
                {
                    _itemsView.DropOverlay.Visibility = Visibility.Collapsed;
                }
                else
                {
                    _itemsView.DropOverlayText.Text = GetDefaultDropOverlayText();
                    _itemsView.DropOverlay.Visibility = Visibility.Visible;
                }
            }
        }
        else
        {
            ClearDropTargetHighlight();
        }

        e.Effects = e.Data.GetDataPresent(InternalDragFormat) ? DragDropEffects.Move : DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnWindowDragLeave(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(FenceMemoView.ChecklistDragFormat))
            return;

        _isDragHovering = false;
        ClearDropTargetHighlight();
        if (_itemsView != null)
        {
            _itemsView.DropOverlay.Visibility = Visibility.Collapsed;
            _itemsView.SetBreadcrumbDropHighlight(false);
        }
        _memoView?.ShowDropOverlay(false);
        ApplyVisualStyle(animate: true);
    }

    private void OnWindowDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(FenceMemoView.ChecklistDragFormat))
            return;

        _isDragHovering = false;
        ClearDropTargetHighlight();
        if (_itemsView != null)
        {
            _itemsView.DropOverlay.Visibility = Visibility.Collapsed;
            _itemsView.SetBreadcrumbDropHighlight(false);
        }
        _memoView?.ShowDropOverlay(false);
        ApplyVisualStyle(animate: true);
        e.Handled = true;

        if (Data.Kind == FenceKind.Memo)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
                e.Data.GetData(DataFormats.FileDrop) is string[] memoPaths)
            {
                var imagePaths = memoPaths.Where(MemoAttachmentService.IsSupportedImageFile).ToArray();
                if (imagePaths.Length > 0)
                {
                    var (added, skipped) = MemoAttachmentService.SaveImageFiles(
                        _manager.Storage.ConfigDirectory, Data.Id, imagePaths);
                    if (added.Count > 0)
                    {
                        AddMemoImageAttachments(added);
                    }
                    if (skipped.Count > 0)
                    {
                        ConfirmDialog.ShowAlert($"以下图片超过 10 MB 或无法读取：{string.Join("、", skipped)}", "贴图提示", owner: this);
                    }
                }

                string imported = MemoHelper.ReadDroppedTextFiles(memoPaths);
                if (!string.IsNullOrWhiteSpace(imported))
                {
                    AppendDroppedContentToMemo(imported);
                }
            }
            else if (e.Data.GetDataPresent(DataFormats.UnicodeText) &&
                     e.Data.GetData(DataFormats.UnicodeText) is string droppedText)
            {
                AppendDroppedContentToMemo(droppedText);
            }
            return;
        }

        var (hitTile, hitSection) = HitTestDropTarget(e);

        // 1. 跨围栏移动、拖入子围栏或拖拽重排（可跨分区）
        if (Data.Kind == FenceKind.Custom &&
            e.Data.GetDataPresent(InternalDragFormat) &&
            e.Data.GetData(InternalDragFormat) is string payload)
        {
            var parts = payload.Split('|', 2);
            if (parts.Length == 2 && parts[0] != Data.Id)
            {
                var targetGroupPath = new List<string>();
                if (hitSection != null &&
                    FenceItemHelper.FindItemLocation(Data.Items, hitSection.Id) is { } sectionLoc)
                {
                    targetGroupPath.AddRange(sectionLoc.AncestorChain.Select(a => a.Id));
                    targetGroupPath.Add(hitSection.Id);
                }

                if (_manager.MoveItemBetweenFences(parts[0], parts[1], Data.Id, targetGroupPath))
                {
                    PlayMicroBounce(1.018, 240);
                    PlayBadgeTwinkle();
                }
                return;
            }
            if (parts.Length == 2 && parts[0] == Data.Id)
            {
                string draggedId = parts[1];
                if (hitTile != null && string.Equals(hitTile.Model.Id, draggedId, StringComparison.Ordinal))
                    return;
                if (hitSection != null && string.Equals(hitSection.Id, draggedId, StringComparison.Ordinal))
                    return;

                if (CanDropInternal(draggedId, hitTile, hitSection) &&
                    ApplyInternalDrop(draggedId, hitTile, hitSection))
                {
                    RefreshItems();
                    _manager.SaveContent();
                    PlayMicroBounce(1.012, 190);
                }
                return;
            }
        }

        // 2. 外部文件/文件夹拖放
        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            if (Data.Kind == FenceKind.Custom)
            {
                var targetList = ResolveDropTargetCustomList(hitSection);
                AddExternalPathsToCustomList(paths, targetList);
            }
            else if (Data.Kind == FenceKind.FolderPortal)
            {
                CopyFilesToPortalFolder(paths);
            }
            PlayMicroBounce(1.018, 240);
            PlayBadgeTwinkle();
            return;
        }

        // 3. 浏览器网址拖放到自定义围栏
        if (Data.Kind == FenceKind.Custom &&
            e.Data.GetDataPresent(DataFormats.UnicodeText) &&
            e.Data.GetData(DataFormats.UnicodeText) is string text)
        {
            string trimmed = text.Trim();
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                var targetList = ResolveDropTargetCustomList(hitSection);
                if (!FenceItemHelper.ContainsPath(targetList, trimmed, recursive: false))
                {
                    targetList.Add(new FenceItem
                    {
                        DisplayName = uri.Host,
                        TargetPath = trimmed,
                        IsDirectory = false
                    });
                    RefreshItems();
                    _manager.SaveContent();
                }
            }
        }
    }

    private List<FenceItem> ResolveDropTargetCustomList(FenceItem? section)
    {
        if (section is { IsGroup: true })
        {
            section.IsCollapsed = false;
            return section.Children ??= [];
        }
        return Data.Items;
    }

    private bool CanAcceptDrop(IDataObject data)
    {
        if (Data.Kind is FenceKind.Clock or FenceKind.Agenda)
            return false;
        if (Data.Kind == FenceKind.Memo)
        {
            if (data.GetDataPresent(FenceMemoView.ChecklistDragFormat))
                return false;
            if (data.GetDataPresent(DataFormats.FileDrop) &&
                data.GetData(DataFormats.FileDrop) is string[] files)
            {
                return files.Any(f => MemoHelper.IsSupportedTextFile(f) || MemoAttachmentService.IsSupportedImageFile(f));
            }
            if (data.GetDataPresent(DataFormats.UnicodeText))
            {
                string? text = data.GetData(DataFormats.UnicodeText) as string;
                return !string.IsNullOrWhiteSpace(text);
            }
            return false;
        }
        if (data.GetDataPresent(InternalDragFormat))
            return Data.Kind == FenceKind.Custom;
        if (data.GetDataPresent(DataFormats.FileDrop))
            return !(Data.Kind == FenceKind.FolderPortal && _isDraggingOutItem);
        if (Data.Kind == FenceKind.Custom && data.GetDataPresent(DataFormats.UnicodeText))
        {
            string? text = data.GetData(DataFormats.UnicodeText) as string;
            return !string.IsNullOrWhiteSpace(text) &&
                   (text.Trim().StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    text.Trim().StartsWith("https://", StringComparison.OrdinalIgnoreCase));
        }
        return false;
    }

    private void AddExternalPathsToCustomList(string[] paths, List<FenceItem> targetList)
    {
        bool changed = false;
        foreach (string path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            bool isDir = Directory.Exists(path);
            if (!isDir && !File.Exists(path)) continue;

            if (FenceItemHelper.ContainsPath(targetList, path, recursive: false))
                continue;

            string name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(name)) name = path;

            targetList.Add(new FenceItem
            {
                DisplayName = FolderPortalService.GetFriendlyDisplayName(name, isDir),
                TargetPath = path,
                IsDirectory = isDir
            });
            changed = true;
        }

        if (changed)
        {
            RefreshItems();
            _manager.SaveContent();
        }
    }

    private async void CopyFilesToPortalFolder(string[] paths)
    {
        string? portalPath = CurrentPortalDirectory;
        if (string.IsNullOrWhiteSpace(portalPath))
            return;

        try
        {
            var (portalExists, skippedDirs, failedFiles) = await Task.Run(() =>
            {
                if (!Directory.Exists(portalPath))
                    return (false, 0, 0);

                int dirSkipped = 0;
                int fileFailed = 0;
                foreach (string src in paths)
                {
                    try
                    {
                        if (Directory.Exists(src))
                        {
                            dirSkipped++;
                            continue;
                        }
                        if (!File.Exists(src)) continue;

                        string? srcDir = Path.GetDirectoryName(src);
                        if (srcDir != null && srcDir.Equals(portalPath, StringComparison.OrdinalIgnoreCase))
                            continue;

                        string dest = GetNonConflictingPath(portalPath, Path.GetFileName(src));
                        File.Copy(src, dest, overwrite: false);
                    }
                    catch
                    {
                        fileFailed++;
                    }
                }
                return (true, dirSkipped, fileFailed);
            });

            if (!portalExists || _allowClose || !IsLoaded) return;
            RefreshItems();

            if (skippedDirs > 0 || failedFiles > 0)
            {
                var notes = new List<string>();
                if (skippedDirs > 0) notes.Add($"已跳过 {skippedDirs} 个文件夹（传送门拖放暂仅支持复制单个或多个文件）。");
                if (failedFiles > 0) notes.Add($"{failedFiles} 个文件因权限不足或正在被占用未能复制。");
                ConfirmDialog.ShowAlert(string.Join("\n", notes), "文件复制提示", isError: failedFiles > 0);
            }
        }
        catch (OperationCanceledException)
        {
            // 窗口关闭或应用退出时安全忽略
        }
        catch
        {
            // 防止 async void 未捕获异常崩溃主进程
        }
    }

    private static string GetNonConflictingPath(string folder, string fileName)
    {
        string candidate = Path.Combine(folder, fileName);
        if (!File.Exists(candidate)) return candidate;

        string stem = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        int index = 2;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(folder, $"{stem} ({index++}){ext}");
        }
        return candidate;
    }
}
