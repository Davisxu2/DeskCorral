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
    private CancellationTokenSource? _refreshCts;

    private void CancelRefresh()
    {
        _refreshCts?.Cancel();
        _refreshCts?.Dispose();
        _refreshCts = null;
    }

    public void RefreshItems() => RefreshItems(recheckMissingTargets: true);

    /// <summary>“显示缩略图”开关变化后重建图标（不重新检查失效路径）。</summary>
    public void RefreshIconsIfThumbnailSettingChanged()
    {
        if (_tiles.Count > 0 && _lastBuiltShowThumbnails != _manager.Settings.ShowThumbnails)
            RefreshItems(recheckMissingTargets: false);
    }

    private void RefreshItems(bool recheckMissingTargets)
    {
        if (Data.Kind is FenceKind.Clock or FenceKind.Memo or FenceKind.Agenda || _itemsView == null)
            return;

        CancelRefresh();
        int version = ++_refreshItemsVersion;
        if (Data.Kind == FenceKind.FolderPortal)
        {
            string? portalPath = CurrentPortalDirectory;
            var sortMode = Data.SortMode;
            bool descending = Data.SortDescending;
            bool showHidden = Data.PortalShowHiddenFiles;
            _refreshCts = new();
            _ = RefreshPortalItemsAsync(portalPath, sortMode, descending, showHidden, version, _refreshCts.Token);
            return;
        }

        // 子组以内嵌分区显示，自定义围栏始终停留在根层级
        _currentGroupPathIds.Clear();
        var (currentList, breadcrumbChain) = ResolveCurrentCustomLevel();
        SyncBreadcrumbUi(breadcrumbChain, currentList.Count);

        var customSort = Data.SortMode;
        bool customDesc = Data.SortDescending;

        // 仅在需要重检失效路径时采集轻量路径元组；折叠/展开分区时直接复用已有缺失检测缓存，零磁盘 IO 瞬切。
        if (!recheckMissingTargets && customSort == FenceSortMode.Manual)
        {
            _customSortOrder = null;
            _unfilteredItems = new List<FenceItem>(currentList);
            _lastPortalDirExists = true;
            ApplyFilteredItems(version);
            return;
        }

        var snapshot = customSort == FenceSortMode.Manual ? [] : FenceItemHelper.CloneItems(Data.Items);
        List<(string TargetPath, bool IsDirectory)>? targetProbeList = null;
        if (recheckMissingTargets)
        {
            targetProbeList = [];
            foreach (var entry in FenceItemHelper.EnumerateAllEntries(Data.Items))
            {
                if (!string.IsNullOrWhiteSpace(entry.TargetPath) && !FenceItemHelper.IsWebUrl(entry.TargetPath))
                {
                    targetProbeList.Add((entry.TargetPath, entry.IsDirectory));
                }
            }
        }

        _refreshCts = new();
        _ = RefreshCustomItemsAsync(snapshot, targetProbeList, customSort, customDesc, version, _refreshCts.Token);
    }

    private async Task RefreshPortalItemsAsync(
        string? portalPath,
        FenceSortMode sortMode,
        bool descending,
        bool showHiddenFiles,
        int version, CancellationToken token)
    {
        try
        {
            var (items, exists) = await Task.Run(() =>
            {
                bool dirExists = !string.IsNullOrWhiteSpace(portalPath) && Directory.Exists(portalPath);
                var scanned = dirExists
                    ? FolderPortalService.ScanDirectory(portalPath, sortMode, descending, showHiddenFiles, token)
                    : [];
                return (scanned, dirExists);
            }, token);

            if (_allowClose || !IsLoaded || version != _refreshItemsVersion) return;

            // 若当前浏览的子目录在外部被删除/移动，自动安全回退至最近存在的父级直至根目录
            if (!exists && _portalNav.IsInSubfolder && _portalNav.ReconcileExistingDirectory())
            {
                SetupPortalWatcher();
                UpdateHeaderMetadata();
                RefreshItems(recheckMissingTargets: false);
                return;
            }

            _unfilteredItems = items;
            _missingPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _totalMissingEntriesCount = 0;
            _lastPortalDirExists = exists;
            SyncPortalBreadcrumbUi(items.Count);
            ApplyFilteredItems(version);
        }
        catch (OperationCanceledException)
        {
            // 窗口或 Dispatcher 关闭时安全忽略
        }
    }

    private async Task RefreshCustomItemsAsync(
        List<FenceItem> snapshot,
        List<(string TargetPath, bool IsDirectory)>? targetProbeList,
        FenceSortMode sortMode,
        bool descending,
        int version, CancellationToken token)
    {
        try
        {
            var (order, missing, totalMissing) = await Task.Run(() =>
            {
                // 每一层（根目录与每个子组）各自排序，只记录显示顺序的 Id，回到 UI 线程再映射到实时模型
                Dictionary<string, List<string>>? sorted = null;
                if (sortMode != FenceSortMode.Manual)
                {
                    sorted = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                    CollectSortOrder(snapshot, string.Empty, sortMode, descending, sorted, token);
                }
                if (targetProbeList == null)
                {
                    return (sorted, (HashSet<string>?)null, -1);
                }

                var missingSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int missingCount = 0;
                for (int i = 0; i < targetProbeList.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var (path, isDir) = targetProbeList[i];
                    bool exists = isDir ? Directory.Exists(path) : File.Exists(path);
                    if (!exists)
                    {
                        missingCount++;
                        missingSet.Add(path);
                    }
                }
                return (sorted, (HashSet<string>?)missingSet, missingCount);
            }, token);

            if (_allowClose || !IsLoaded || version != _refreshItemsVersion) return;
            // 排序结果只保存 Id 顺序，显示时映射回实时模型实例，避免编辑/移除/重命名作用在深拷贝副本上
            _customSortOrder = Data.SortMode == FenceSortMode.Manual ? null : order;
            _unfilteredItems = GetDisplayChildren(null).ToList();
            if (missing != null)
            {
                _missingPaths = missing;
                _totalMissingEntriesCount = totalMissing;
            }
            _lastPortalDirExists = true;
            ApplyFilteredItems(version);
        }
        catch (OperationCanceledException)
        {
            // 窗口或 Dispatcher 关闭时安全忽略
        }
    }

    private static void CollectSortOrder(
        List<FenceItem> list,
        string key,
        FenceSortMode sortMode,
        bool descending,
        Dictionary<string, List<string>> sink, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var sorted = FenceItemHelper.SortCustomItems(list, sortMode, descending, token);
        sink[key] = sorted.Select(i => i.Id).ToList();
        foreach (var item in list)
        {
            if (item is { IsGroup: true, Children: not null })
                CollectSortOrder(item.Children, item.Id, sortMode, descending, sink, token);
        }
    }

    /// <summary>某一层（null 为根目录）在当前排序方式下的显示顺序，返回实时模型实例。</summary>
    private IReadOnlyList<FenceItem> GetDisplayChildren(FenceItem? group)
    {
        List<FenceItem> live = group == null ? Data.Items : (group.Children ?? []);
        if (_customSortOrder == null || Data.SortMode == FenceSortMode.Manual ||
            !_customSortOrder.TryGetValue(group?.Id ?? string.Empty, out var ids))
        {
            return live;
        }

        var lookup = new Dictionary<string, FenceItem>(live.Count, StringComparer.Ordinal);
        foreach (var item in live)
        {
            if (item != null) lookup.TryAdd(item.Id, item);
        }

        var ordered = new List<FenceItem>(live.Count);
        foreach (string id in ids)
        {
            if (lookup.Remove(id, out var item)) ordered.Add(item);
        }
        // 排序快照之后新加入的条目暂时追加在末尾，下一次后台排序会归位
        foreach (var item in live)
        {
            if (item != null && lookup.ContainsKey(item.Id)) ordered.Add(item);
        }
        return ordered;
    }

    /// <summary>自动排序切换为手动排位前，把每一层当前的显示顺序写回模型，避免顺序“跳回”。</summary>
    private void MaterializeDisplayOrderAsManual()
    {
        if (Data.Kind != FenceKind.Custom || Data.SortMode == FenceSortMode.Manual) return;
        if (_customSortOrder == null)
        {
            _customSortOrder = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            CollectSortOrder(Data.Items, string.Empty, Data.SortMode, Data.SortDescending, _customSortOrder);
        }
        MaterializeLevel(null);
        _customSortOrder = null;

        void MaterializeLevel(FenceItem? group)
        {
            var ordered = GetDisplayChildren(group).ToList();
            var live = group == null ? Data.Items : (group.Children ??= []);
            live.Clear();
            live.AddRange(ordered);
            foreach (var child in ordered)
            {
                if (child.IsGroup) MaterializeLevel(child);
            }
        }
    }

    private void ApplyFilteredItems(int version)
    {
        if (Data.Kind == FenceKind.Custom)
        {
            bool searching = !string.IsNullOrWhiteSpace(_activeSearchQuery);
            var structure = FenceSectionLayout.BuildStructure(
                Data.Items,
                GetDisplayChildren,
                _activeSearchQuery,
                excludeCanvasGroups: !searching);
            List<FenceItem> canvasGroups = searching
                ? []
                : GetDisplayChildren(null).Where(i => i.HasCanvasBounds).ToList();
            ApplyRefreshedLayout(structure, canvasGroups, version, portalDirExists: true);
            return;
        }

        var visibleItems = FenceItemHelper.FilterItems(_unfilteredItems, _activeSearchQuery);
        ApplyRefreshedLayout(FenceSectionLayout.BuildStructure(visibleItems), [], version, _lastPortalDirExists);
    }

    private string BuildLayoutSignature(List<FenceLayoutRow> structure, List<FenceItem> canvasGroups)
    {
        var sb = new System.Text.StringBuilder((structure.Count + canvasGroups.Count) * 28);
        foreach (var row in structure)
        {
            sb.Append((int)row.Kind).Append(':').Append(row.Depth).Append(':').Append(row.Group?.Id);
            if (row.Kind == FenceLayoutRowKind.SectionHeader)
            {
                sb.Append(':').Append(row.Group?.DisplayName).Append(':').Append(row.IsCollapsed).Append(':').Append(row.EntryCount);
            }
            else if (row.Kind == FenceLayoutRowKind.Tiles)
            {
                sb.Append(':').Append(row.Items.Count);
            }
            sb.Append('|');
        }
        foreach (var g in canvasGroups)
        {
            sb.Append("C:").Append(g.Id).Append(':')
              .Append(g.DisplayName).Append(':')
              .Append(g.IsCollapsed).Append(':')
              .Append(g.CanvasLeft).Append(',').Append(g.CanvasTop).Append(',')
              .Append(g.CanvasWidth).Append(',').Append(g.CanvasHeight).Append(':')
              .Append(GetDisplayChildren(g).Count).Append('|');
        }
        return sb.ToString();
    }

    private void ApplyRefreshedLayout(
        List<FenceLayoutRow> structure,
        List<FenceItem> canvasGroups,
        int version,
        bool portalDirExists)
    {
        if (_itemsView == null || version != _refreshItemsVersion) return;

        var entries = new List<FenceItem>();
        foreach (var row in structure)
        {
            if (row.Kind == FenceLayoutRowKind.Tiles) entries.AddRange(row.Items);
        }
        foreach (var g in canvasGroups)
        {
            entries.AddRange(GetDisplayChildren(g));
        }

        string signature = BuildLayoutSignature(structure, canvasGroups);
        bool structureChanged = !string.Equals(signature, _lastLayoutSignature, StringComparison.Ordinal);
        _layoutStructure = structure;
        _canvasGroupsSnapshot = canvasGroups;
        _lastLayoutSignature = signature;
        ApplyRefreshedItems(entries, version, portalDirExists, structureChanged);
    }

    private static string BuildGroupPreviewSignature(FenceItem group, out List<FenceItem> previewEntries, out int childCount)
    {
        childCount = FenceItemHelper.CountDescendantEntries(group);
        previewEntries = FenceItemHelper.GetPreviewEntries(group, maxCount: 4);
        if (previewEntries.Count == 0) return string.Empty;
        return string.Join("|", previewEntries.Select(e => e.TargetPath));
    }

    private void UpdateHeaderItemCount(int count)
    {
        if (Data.Kind != FenceKind.Custom || HeaderMetaText == null) return;
        HeaderMetaText.Text = $"{count} 项";
        HeaderMetaText.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyRefreshedItems(List<FenceItem> sourceItems, int version, bool portalDirExists, bool structureChanged)
    {
        if (_itemsView == null || version != _refreshItemsVersion) return;
        UpdateHeaderItemCount(Data.Kind == FenceKind.Custom
            ? FenceItemHelper.CountEntriesAndGroups(Data.Items).EntryCount
            : _unfilteredItems.Count);

        int iconSize = Math.Clamp(Data.IconSize, 24, 72);
        var dpi = VisualTreeHelper.GetDpi(this);
        double dpiScale = Math.Max(1.0, Math.Max(dpi.DpiScaleX, dpi.DpiScaleY));
        int requestedIconPx = (int)Math.Ceiling(iconSize * dpiScale);

        // 若条目序列、子组预览签名、失效标记、图标尺寸与 DPI 档位完全一致，跳过视觉树重建，杜绝抖动
        bool sameJumboTier = (_lastBuiltIconRequestPx > 48) == (requestedIconPx > 48);
        bool allowThumbnails = _manager.Settings.ShowThumbnails;
        if (iconSize == _lastBuiltIconSize && sameJumboTier && allowThumbnails == _lastBuiltShowThumbnails &&
            IsTileListUnchanged(sourceItems))
        {
            foreach (var t in _tiles)
            {
                t.IsMissing = !t.IsGroup && _missingPaths.Contains(t.Model.TargetPath);
            }
            if (structureChanged) SyncCanvasSubFences();
            RebuildTileRows(force: structureChanged);
            UpdateEmptyHintState(portalDirExists);
            return;
        }

        CancelPendingIconLoads();
        _visibleTiles.Clear();
        _selectedTile = null;
        _dropTargetTile = null;
        _dropTargetRow = null;
        _tiles.Clear();
        _tileById.Clear();
        _lastBuiltIconSize = iconSize;
        _lastBuiltIconRequestPx = requestedIconPx;
        _lastBuiltShowThumbnails = allowThumbnails;

        foreach (var item in sourceItems)
        {
            int count = 0;
            string signature = item.IsGroup ? BuildGroupPreviewSignature(item, out _, out count) : string.Empty;
            var tile = new FenceItemTileViewModel
            {
                Model = item,
                IconSize = iconSize,
                ChildCount = count,
                PreviewSignature = signature,
                IsMissing = !item.IsGroup && _missingPaths.Contains(item.TargetPath)
            };
            _tiles.Add(tile);
            _tileById.TryAdd(item.Id, tile);
        }

        SyncCanvasSubFences();
        RebuildTileRows(force: true);
        UpdateEmptyHintState(portalDirExists);
        _itemsView.QueueVisibleTiles();
    }

    private HashSet<FenceItemTileViewModel> _visibleTiles = [];

    private void LoadVisibleIcons(HashSet<FenceItemTileViewModel> visible)
    {
        if (_resourcesCleanedUp || _allowClose) return;
        visible.RemoveWhere(tile => !_tileById.TryGetValue(tile.Model.Id, out var current) || current != tile);
        if (_visibleTiles.SetEquals(visible)) return;
        CancelPendingIconLoads();
        foreach (var tile in _visibleTiles)
        {
            if (visible.Contains(tile)) continue;
            tile.Icon = null;
            if (tile.IsGroup)
                for (int i = 0; i < 4; i++) tile.SetPreviewIcon(i, null);
        }
        _visibleTiles = visible;
        int requestedIconPx = _lastBuiltIconRequestPx;
        int previewIconPx = Math.Clamp(requestedIconPx / 2, 24, 48);
        bool allowThumbnails = _lastBuiltShowThumbnails;
        List<(FenceItemTileViewModel Tile, int PreviewSlot, string Path, bool IsDirectory, int IconPx)>? missingIcons = null;
        List<(FenceItemTileViewModel Tile, string Path, bool IsDirectory, int IconPx)>? typeIconRequests = null;
        foreach (var tile in visible)
        {
            var item = tile.Model;
            if (item.IsGroup)
            {
                var previewEntries = FenceItemHelper.GetPreviewEntries(item, maxCount: 4);
                for (int slot = 0; slot < previewEntries.Count && slot < 4; slot++)
                {
                    var previewEntry = previewEntries[slot];
                    if (ShellIconHelper.TryGetCachedIcon(previewEntry.TargetPath, previewEntry.IsDirectory, previewIconPx, out var cachedPreview))
                    {
                        tile.SetPreviewIcon(slot, cachedPreview);
                    }
                    else
                    {
                        missingIcons ??= [];
                        missingIcons.Add((tile, slot, previewEntry.TargetPath, previewEntry.IsDirectory, previewIconPx));
                    }
                }

            }
            else
            {
                // 两段式：已有真实图标/缩略图直接用；否则先放扩展名类型图标占位，再由真实车道替换
                bool wantsThumbnail = allowThumbnails && ShellIconHelper.IsThumbnailEligible(item.TargetPath, item.IsDirectory);
                ImageSource? display = null;
                bool hasFinal = wantsThumbnail
                    ? ShellIconHelper.TryGetCachedThumbnail(item.TargetPath, out display)
                    : ShellIconHelper.TryGetCachedIcon(item.TargetPath, item.IsDirectory, requestedIconPx, out display);

                if (!hasFinal &&
                    !ShellIconHelper.TryGetCachedIcon(item.TargetPath, item.IsDirectory, requestedIconPx, out display) &&
                    !IconLanePolicy.RequiresRealIcon(item.TargetPath, item.IsDirectory) &&
                    !ShellIconHelper.TryGetCachedTypeIcon(item.TargetPath, item.IsDirectory, requestedIconPx, out display))
                {
                    display = null;
                }

                if (display != null) tile.Icon = display;

                if (!hasFinal)
                {
                    missingIcons ??= [];
                    missingIcons.Add((tile, -1, item.TargetPath, item.IsDirectory, requestedIconPx));
                    if (display == null && !IconLanePolicy.RequiresRealIcon(item.TargetPath, item.IsDirectory))
                    {
                        typeIconRequests ??= [];
                        typeIconRequests.Add((tile, item.TargetPath, item.IsDirectory, requestedIconPx));
                    }
                }
            }
        }

        if (missingIcons is { Count: > 0 })
        {
            var cts = new CancellationTokenSource();
            _iconLoadCts = cts;
            _ = LoadMissingIconsAsync(missingIcons, typeIconRequests, allowThumbnails, cts.Token);
        }
    }

    private void CancelPendingIconLoads()
    {
        var cts = _iconLoadCts;
        _iconLoadCts = null;
        if (cts != null)
        {
            cts.Cancel();
            cts.Dispose();
        }
    }

    private async Task LoadMissingIconsAsync(
        List<(FenceItemTileViewModel Tile, int PreviewSlot, string Path, bool IsDirectory, int IconPx)> missingIcons,
        List<(FenceItemTileViewModel Tile, string Path, bool IsDirectory, int IconPx)>? typeIconRequests,
        bool allowThumbnails,
        CancellationToken ct)
    {
        const int batchSize = 12;
        var batchTasks = new Task<ImageSource?>[batchSize];
        var batchItems = new (FenceItemTileViewModel Tile, int PreviewSlot)[batchSize];
        var readyToApply = new List<(FenceItemTileViewModel Tile, int PreviewSlot, ImageSource Icon)>(batchSize);

        try
        {
            // 阶段 1：类型车道（仅扩展名、零磁盘/网络访问），整体一次性应用，消除空白图标
            if (typeIconRequests is { Count: > 0 })
            {
                var typeTasks = new Task<ImageSource?>[typeIconRequests.Count];
                for (int i = 0; i < typeIconRequests.Count; i++)
                {
                    var req = typeIconRequests[i];
                    typeTasks[i] = ShellIconHelper.GetTypeIconAsync(req.Path, req.IsDirectory, req.IconPx, ct);
                }
                await Task.WhenAll(typeTasks).ConfigureAwait(false);
                if (ct.IsCancellationRequested || _allowClose)
                    return;

                var typeResults = new (FenceItemTileViewModel Tile, ImageSource? Icon)[typeIconRequests.Count];
                for (int i = 0; i < typeTasks.Length; i++)
                    typeResults[i] = (typeIconRequests[i].Tile, typeTasks[i].Result);

                await Dispatcher.InvokeAsync(() =>
                {
                    if (_allowClose || ct.IsCancellationRequested) return;
                    foreach (var (tile, icon) in typeResults)
                    {
                        if (icon != null && tile.Icon == null)
                            tile.Icon = icon;
                    }
                }, DispatcherPriority.Background, ct);
            }

            // 阶段 2：真实车道（exe/lnk 等优先，网络路径最后；慢网络根路径由 ShellIconHelper 短期拉黑）
            missingIcons = missingIcons
                .Select(m => (Item: m, Priority: IconLanePolicy.GetRealLanePriority(m.Path, m.IsDirectory, ShellIconHelper.IsNetworkPath(m.Path))))
                .OrderBy(x => x.Priority)
                .Select(x => x.Item)
                .ToList();

            for (int offset = 0; offset < missingIcons.Count; offset += batchSize)
            {
                if (ct.IsCancellationRequested || _allowClose)
                    return;

                int count = Math.Min(batchSize, missingIcons.Count - offset);
                // 整批一次性入队到 ShellIconHelper 后台 STA 流水线，消除逐条 await 引起的线程池往返气泡
                for (int i = 0; i < count; i++)
                {
                    var req = missingIcons[offset + i];
                    batchItems[i] = (req.Tile, req.PreviewSlot);
                    batchTasks[i] = ShellIconHelper.GetIconAsync(req.Path, req.IsDirectory, req.IconPx, ct,
                        allowThumbnail: allowThumbnails && req.PreviewSlot < 0);
                }

                Task allBatch = count == batchSize
                    ? Task.WhenAll(batchTasks)
                    : Task.WhenAll(batchTasks.AsSpan(0, count).ToArray());
                await allBatch.ConfigureAwait(false);

                if (ct.IsCancellationRequested || _allowClose)
                    return;

                readyToApply.Clear();
                for (int i = 0; i < count; i++)
                {
                    var icon = batchTasks[i].Result;
                    if (icon != null)
                    {
                        readyToApply.Add((batchItems[i].Tile, batchItems[i].PreviewSlot, icon));
                    }
                    batchTasks[i] = null!;
                }

                if (readyToApply.Count > 0)
                {
                    var toApply = readyToApply.ToArray();
                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (_allowClose || ct.IsCancellationRequested) return;
                        for (int i = 0; i < toApply.Length; i++)
                        {
                            if (toApply[i].PreviewSlot < 0)
                                toApply[i].Tile.Icon = toApply[i].Icon;
                            else
                                toApply[i].Tile.SetPreviewIcon(toApply[i].PreviewSlot, toApply[i].Icon);
                        }
                    }, DispatcherPriority.Background, ct);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 刷新被新版本覆盖或窗口关闭时安全取消
        }
        catch (ObjectDisposedException)
        {
            // 窗口关闭后忽略
        }
    }

    private void UpdateEmptyHintState(bool portalDirExists)
    {
        if (_itemsView == null) return;
        if (_layoutStructure.Count == 0 && _canvasSubFences.Count == 0)
        {
            if (!string.IsNullOrWhiteSpace(_activeSearchQuery))
            {
                _itemsView.EmptyHintText.Text = $"未找到匹配 “{_activeSearchQuery.Trim()}” 的项目";
            }
            else if (Data.Kind == FenceKind.Custom && _currentGroupPathIds.Count > 0)
            {
                _itemsView.EmptyHintText.Text = "当前子组为空，可拖放文件至此或右键新建子组";
            }
            else
            {
                _itemsView.EmptyHintText.Text = Data.Kind == FenceKind.FolderPortal
                    ? (portalDirExists ? "该文件夹目前为空" : "映射的文件夹不存在或已被移动")
                    : "将文件、快捷方式或文件夹拖放到此处";
            }
            _itemsView.EmptyHintText.Visibility = Visibility.Visible;
        }
        else
        {
            _itemsView.EmptyHintText.Visibility = Visibility.Collapsed;
        }
    }

    private bool IsTileListUnchanged(List<FenceItem> sourceItems)
    {
        if (_tiles.Count != sourceItems.Count) return false;
        for (int i = 0; i < sourceItems.Count; i++)
        {
            var existingTile = _tiles[i];
            var existing = existingTile.Model;
            var incoming = sourceItems[i];
            if (!string.Equals(existing.Id, incoming.Id, StringComparison.Ordinal) ||
                existing.Kind != incoming.Kind ||
                !string.Equals(existing.TargetPath, incoming.TargetPath, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(existing.DisplayName, incoming.DisplayName, StringComparison.Ordinal) ||
                existing.IsDirectory != incoming.IsDirectory)
            {
                return false;
            }

            if (incoming.IsGroup)
            {
                string nextSig = BuildGroupPreviewSignature(incoming, out _, out int nextCount);
                if (existingTile.ChildCount != nextCount ||
                    !string.Equals(existingTile.PreviewSignature, nextSig, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
        }
        return true;
    }

    private void OnItemsViewportSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) < 1.0) return;
        UpdateCanvasViewportBounds();
        RebuildTileRows(force: false);
    }

    private void UpdateCanvasViewportBounds()
    {
        if (_canvasSubFences.Count == 0) return;
        double usable = GetItemsCanvasUsableWidth();
        foreach (var card in _canvasSubFences)
            card.ViewportWidth = usable;
    }

    private double GetItemsCanvasUsableWidth()
    {
        if (_itemsView != null && _itemsView.CanvasViewportWidth > 20)
            return _itemsView.CanvasViewportWidth;
        double w = ActualWidth > 20 ? ActualWidth : Width;
        return Math.Max(CanvasSubFenceGeometry.MinWidth + CanvasSubFenceGeometry.EdgePadding * 2, w - 18);
    }

    private void SyncCanvasSubFences()
    {
        if (_itemsView == null || Data.Kind != FenceKind.Custom ||
            !string.IsNullOrWhiteSpace(_activeSearchQuery) ||
            _canvasGroupsSnapshot.Count == 0)
        {
            _canvasSubFences = [];
            _itemsView?.SetCanvasSubFences(null);
            return;
        }

        var prevZ = new Dictionary<string, int>(_canvasSubFences.Count, StringComparer.Ordinal);
        foreach (var existing in _canvasSubFences)
            prevZ[existing.Id] = existing.ZIndex;

        bool canEdit = !(Data.IsLocked || _manager.Settings.LockAllFences);
        double usableWidth = GetItemsCanvasUsableWidth();
        int snapGrid = _manager.Settings.EnableSnapToGrid ? Math.Max(0, _manager.Settings.GridSize) : 0;

        var list = new List<CanvasSubFenceViewModel>(_canvasGroupsSnapshot.Count);
        foreach (var group in _canvasGroupsSnapshot)
        {
            var children = GetDisplayChildren(group);
            var cardTiles = new List<FenceItemTileViewModel>(children.Count);
            foreach (var child in children)
            {
                if (_tileById.TryGetValue(child.Id, out var tile))
                    cardTiles.Add(tile);
            }

            int z = prevZ.TryGetValue(group.Id, out int existingZ) ? existingZ : ++_canvasSubFenceZCounter;
            list.Add(new CanvasSubFenceViewModel
            {
                Group = group,
                Tiles = cardTiles,
                EntryCount = FenceItemHelper.CountDescendantEntries(group),
                CanEditLayout = canEdit,
                ZIndex = z,
                ViewportWidth = usableWidth,
                SnapGridSize = snapGrid
            });
        }

        _canvasSubFences = list;
        _itemsView.SetCanvasSubFences(_canvasSubFences);
    }

    private void RebuildTileRows(bool force)
    {
        if (_itemsView == null) return;

        int iconSize = Math.Clamp(Data.IconSize, 24, 72);
        double tileSlotWidth = Math.Max(74.0, iconSize + 36.0) + 6.0;
        double viewportWidth = _itemsView.ItemsPanel.ActualWidth > 20
            ? _itemsView.ItemsPanel.ActualWidth
            : (ActualWidth > 20 ? ActualWidth : Width);
        // 扣除左右 Padding(14) 与可能出现的滚动条宽度(12)；每层嵌套分区再左右各缩进一档
        double baseUsable = viewportWidth - 28.0;
        int ColumnsForDepth(int depth)
        {
            double usable = Math.Max(tileSlotWidth, baseUsable - depth * 2 * FenceRowViewModel.SectionIndent - (depth > 0 ? 2 : 0));
            return Math.Max(1, (int)Math.Floor(usable / tileSlotWidth));
        }

        int cols = ColumnsForDepth(0);
        long colsKey = 0;
        for (int d = FenceItemHelper.MaxGroupDepth; d >= 0; d--)
        {
            colsKey = colsKey * 1000 + Math.Min(999, ColumnsForDepth(d));
        }

        if (!force && colsKey == _currentRowColumnsKey &&
            (_tileRows.Count > 0 || (_layoutStructure.Count == 0 && _canvasSubFences.Count == 0)))
            return;

        _currentRowColumns = cols;
        _currentRowColumnsKey = colsKey;
        _dropTargetRow = null;
        if (_layoutStructure.Count == 0 && _canvasSubFences.Count == 0)
        {
            _lastCanvasSpacerHeight = 0;
            _cachedNonSpacerHeight = 16.0;
            _tileRows = [];
            _itemsView.ItemsPanel.ItemsSource = _tileRows;
            return;
        }

        var layoutRows = _layoutStructure.Count > 0
            ? FenceSectionLayout.Rechunk(_layoutStructure, ColumnsForDepth)
            : [];
        var nextRows = new List<FenceRowViewModel>(layoutRows.Count + 1);
        double estimatedNonSpacerHeight = 16.0;
        double approxTileRowHeight = iconSize + 52.0;
        foreach (var layoutRow in layoutRows)
        {
            List<FenceItemTileViewModel> rowTiles = [];
            if (layoutRow.Kind == FenceLayoutRowKind.Tiles)
            {
                rowTiles = new List<FenceItemTileViewModel>(layoutRow.Items.Count);
                foreach (var item in layoutRow.Items)
                {
                    if (_tileById.TryGetValue(item.Id, out var tile)) rowTiles.Add(tile);
                }
                estimatedNonSpacerHeight += approxTileRowHeight;
            }
            else if (layoutRow.Kind == FenceLayoutRowKind.SectionHeader)
            {
                estimatedNonSpacerHeight += 30.0;
            }
            else if (layoutRow.Kind == FenceLayoutRowKind.SectionEmpty)
            {
                estimatedNonSpacerHeight += 34.0;
            }
            else if (layoutRow.Kind == FenceLayoutRowKind.SectionFooter)
            {
                estimatedNonSpacerHeight += 8.0;
            }
            nextRows.Add(FenceRowViewModel.Create(layoutRow, rowTiles));
        }

        _cachedNonSpacerHeight = estimatedNonSpacerHeight;
        _lastCanvasSpacerHeight = 0;
        if (_canvasSubFences.Count > 0)
        {
            double requiredHeight = CanvasSubFenceGeometry.ComputeRequiredHeight(
                _canvasSubFences.Select(c => new Rect(c.Left, c.Top, c.Width, c.DisplayHeight)));
            double spacer = Math.Max(0, Math.Ceiling(requiredHeight - estimatedNonSpacerHeight));
            if (spacer > 0)
            {
                _lastCanvasSpacerHeight = spacer;
                nextRows.Add(FenceRowViewModel.Create(new FenceLayoutRow
                {
                    Kind = FenceLayoutRowKind.CanvasSpacer,
                    SpacerHeight = spacer
                }, []));
            }
        }

        // 整批替换 ItemsSource，将 N+1 次行变更通知压减为单次布局刷新
        _tileRows = nextRows;
        _itemsView.ItemsPanel.ItemsSource = _tileRows;
    }
}
