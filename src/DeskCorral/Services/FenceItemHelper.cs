using System.IO;
using DeskCorral.Models;

namespace DeskCorral.Services;

/// <summary>
/// 围栏条目排序、搜索过滤、虚拟子组（组中组）树操作、同围栏拖拽重排与失效路径检测辅助类（纯业务逻辑，完整单元测试覆盖）。
/// </summary>
public static class FenceItemHelper
{
    /// <summary>
    /// 围栏内虚拟子组允许的最大嵌套深度（根目录为 0，1~4 为子组层级）。
    /// </summary>
    public const int MaxGroupDepth = 4;

    public static bool IsWebUrl(string? targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath)) return false;
        return targetPath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
               targetPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 规范化条目树：修复空值/重复 ID、移除非法自环、确保超出最大嵌套深度的子组安全扁平化，绝不丢弃有效条目。
    /// </summary>
    public static void NormalizeItems(List<FenceItem> items, int maxDepth = MaxGroupDepth)
    {
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var activeAncestors = new HashSet<FenceItem>(ReferenceEqualityComparer.Instance);
        NormalizeLevel(items, currentDepth: 0, Math.Max(1, maxDepth), seenIds, activeAncestors);
    }

    private static void NormalizeLevel(
        List<FenceItem> items,
        int currentDepth,
        int maxDepth,
        HashSet<string> seenIds,
        HashSet<FenceItem> activeAncestors)
    {
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item == null)
            {
                items.RemoveAt(i--);
                continue;
            }

            if (string.IsNullOrWhiteSpace(item.Id) || !seenIds.Add(item.Id))
            {
                item.Id = Guid.NewGuid().ToString("N");
                seenIds.Add(item.Id);
            }

            if (!Enum.IsDefined(item.Kind))
            {
                item.Kind = FenceItemKind.Entry;
            }

            item.DisplayName ??= string.Empty;

            if (item.IsGroup)
            {
                item.TargetPath = string.Empty;
                item.IsDirectory = false;
                if (string.IsNullOrWhiteSpace(item.DisplayName))
                {
                    item.DisplayName = "新建子组";
                }

                if (item.HasCanvasBounds)
                {
                    item.CanvasLeft = Math.Max(0, item.CanvasLeft!.Value);
                    item.CanvasTop = Math.Max(0, item.CanvasTop!.Value);
                }
                else
                {
                    item.CanvasLeft = null;
                    item.CanvasTop = null;
                    item.CanvasWidth = null;
                    item.CanvasHeight = null;
                }

                // 防止手工篡改或环引用导致的无限递归
                if (!activeAncestors.Add(item))
                {
                    items.RemoveAt(i--);
                    continue;
                }

                item.Children ??= [];
                if (currentDepth >= maxDepth)
                {
                    // 超出深度上限时将其后代普通条目无损扁平化到当前层，移除过深子组壳
                    var flattened = new List<FenceItem>();
                    CollectAllEntriesSafe(item.Children, flattened, activeAncestors);
                    activeAncestors.Remove(item);
                    items.RemoveAt(i);
                    for (int k = 0; k < flattened.Count; k++)
                    {
                        var entry = flattened[k];
                        if (string.IsNullOrWhiteSpace(entry.Id) || !seenIds.Add(entry.Id))
                        {
                            entry.Id = Guid.NewGuid().ToString("N");
                            seenIds.Add(entry.Id);
                        }
                        entry.Kind = FenceItemKind.Entry;
                        entry.Children = null;
                        items.Insert(i + k, entry);
                    }
                    i += flattened.Count - 1;
                    continue;
                }

                NormalizeLevel(item.Children, currentDepth + 1, maxDepth, seenIds, activeAncestors);
                activeAncestors.Remove(item);
            }
            else
            {
                item.TargetPath ??= string.Empty;
                item.Children = null;
                item.IsCollapsed = false;
                item.CanvasLeft = null;
                item.CanvasTop = null;
                item.CanvasWidth = null;
                item.CanvasHeight = null;
            }
        }
    }

    private static void CollectAllEntriesSafe(
        List<FenceItem> source,
        List<FenceItem> sink,
        HashSet<FenceItem> visited)
    {
        for (int i = 0; i < source.Count; i++)
        {
            var item = source[i];
            if (item == null) continue;
            if (item.IsGroup)
            {
                if (item.Children != null && visited.Add(item))
                {
                    CollectAllEntriesSafe(item.Children, sink, visited);
                    visited.Remove(item);
                }
            }
            else
            {
                sink.Add(item);
            }
        }
    }

    /// <summary>
    /// 递归深拷贝条目列表（供快搜快照等场景使用，隔离后台线程与 UI 集合修改）。
    /// </summary>
    public static List<FenceItem> CloneItems(IEnumerable<FenceItem> source)
    {
        var result = new List<FenceItem>();
        foreach (var item in source)
        {
            if (item == null) continue;
            result.Add(CloneItem(item));
        }
        return result;
    }

    public static FenceItem CloneItem(FenceItem item)
    {
        return new FenceItem
        {
            Id = item.Id,
            Kind = item.Kind,
            DisplayName = item.DisplayName,
            TargetPath = item.TargetPath,
            IsDirectory = item.IsDirectory,
            IsCollapsed = item.IsGroup && item.IsCollapsed,
            CanvasLeft = item.IsGroup ? item.CanvasLeft : null,
            CanvasTop = item.IsGroup ? item.CanvasTop : null,
            CanvasWidth = item.IsGroup ? item.CanvasWidth : null,
            CanvasHeight = item.IsGroup ? item.CanvasHeight : null,
            Children = item.IsGroup && item.Children != null ? CloneItems(item.Children) : (item.IsGroup ? [] : null)
        };
    }

    /// <summary>
    /// 递归枚举所有非子组的实际条目（文件、文件夹、快捷方式、网址）。
    /// </summary>
    public static IEnumerable<FenceItem> EnumerateAllEntries(IEnumerable<FenceItem>? items)
    {
        if (items == null) yield break;
        foreach (var item in items)
        {
            if (item == null) continue;
            if (item.IsGroup)
            {
                if (item.Children != null)
                {
                    foreach (var child in EnumerateAllEntries(item.Children))
                    {
                        yield return child;
                    }
                }
            }
            else
            {
                yield return item;
            }
        }
    }

    /// <summary>
    /// 统计子组内所有后代普通条目数（不含空子组壳本身）。
    /// </summary>
    public static int CountDescendantEntries(FenceItem group)
    {
        if (!group.IsGroup || group.Children == null) return 0;
        int count = 0;
        foreach (var _ in EnumerateAllEntries(group.Children))
        {
            count++;
        }
        return count;
    }

    /// <summary>
    /// 统计整个自定义围栏内的普通条目总数与虚拟子组总数。
    /// </summary>
    public static (int EntryCount, int GroupCount) CountEntriesAndGroups(IEnumerable<FenceItem>? items)
    {
        if (items == null) return (0, 0);
        int entries = 0;
        int groups = 0;
        CountRecursive(items, ref entries, ref groups);
        return (entries, groups);
    }

    private static void CountRecursive(IEnumerable<FenceItem> items, ref int entries, ref int groups)
    {
        foreach (var item in items)
        {
            if (item == null) continue;
            if (item.IsGroup)
            {
                groups++;
                if (item.Children != null)
                {
                    CountRecursive(item.Children, ref entries, ref groups);
                }
            }
            else
            {
                entries++;
            }
        }
    }

    /// <summary>
    /// 递归提取子组内前 N 个普通条目（用于 2x2 迷你九宫格预览图标）。
    /// </summary>
    public static List<FenceItem> GetPreviewEntries(FenceItem group, int maxCount = 4)
    {
        var preview = new List<FenceItem>(Math.Max(0, maxCount));
        if (!group.IsGroup || group.Children == null || maxCount <= 0)
            return preview;

        // 优先取当前子组的直接条目，再补充嵌套子组内的条目，视觉更贴近实际内容
        foreach (var child in group.Children)
        {
            if (child != null && !child.IsGroup)
            {
                preview.Add(child);
                if (preview.Count >= maxCount) return preview;
            }
        }

        foreach (var child in group.Children)
        {
            if (child is { IsGroup: true, Children: not null })
            {
                foreach (var entry in EnumerateAllEntries(child.Children))
                {
                    preview.Add(entry);
                    if (preview.Count >= maxCount) return preview;
                }
            }
        }

        return preview;
    }

    /// <summary>
    /// 检查指定路径是否已存在于集合（可选递归检查所有子组）。
    /// </summary>
    public static bool ContainsPath(IEnumerable<FenceItem>? items, string targetPath, bool recursive = true)
    {
        if (items == null || string.IsNullOrWhiteSpace(targetPath)) return false;
        if (!recursive)
        {
            return items.Any(i => i != null && !i.IsGroup &&
                                  string.Equals(i.TargetPath, targetPath, StringComparison.OrdinalIgnoreCase));
        }

        return EnumerateAllEntries(items)
            .Any(i => string.Equals(i.TargetPath, targetPath, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 根据导航路径 ID 栈解析当前正在查看的条目列表与有效面包屑链；若中间某子组已不存在则自动截断回退。
    /// </summary>
    public static (List<FenceItem> CurrentItems, List<FenceItem> BreadcrumbChain) ResolveGroupPath(
        List<FenceItem> rootItems,
        IReadOnlyList<string>? groupPathIds)
    {
        var current = rootItems;
        var chain = new List<FenceItem>();
        if (groupPathIds == null || groupPathIds.Count == 0)
            return (current, chain);

        for (int i = 0; i < groupPathIds.Count; i++)
        {
            string groupId = groupPathIds[i];
            if (string.IsNullOrWhiteSpace(groupId)) break;

            var group = current.FirstOrDefault(x => x != null && x.IsGroup && string.Equals(x.Id, groupId, StringComparison.Ordinal));
            if (group == null) break;

            group.Children ??= [];
            chain.Add(group);
            current = group.Children;
        }

        return (current, chain);
    }

    /// <summary>
    /// 递归定位任意层级中的条目，返回条目本身、所在父列表及从根到父级的子组链。
    /// </summary>
    public static (FenceItem Item, List<FenceItem> ParentList, List<FenceItem> AncestorChain)? FindItemLocation(
        List<FenceItem> rootItems,
        string itemId)
    {
        if (string.IsNullOrWhiteSpace(itemId)) return null;
        var chain = new List<FenceItem>();
        return FindItemLocationCore(rootItems, itemId, chain);
    }

    private static (FenceItem Item, List<FenceItem> ParentList, List<FenceItem> AncestorChain)? FindItemLocationCore(
        List<FenceItem> list,
        string itemId,
        List<FenceItem> chain)
    {
        for (int i = 0; i < list.Count; i++)
        {
            var item = list[i];
            if (item == null) continue;
            if (string.Equals(item.Id, itemId, StringComparison.Ordinal))
            {
                return (item, list, chain.ToList());
            }

            if (item.IsGroup && item.Children != null)
            {
                chain.Add(item);
                var found = FindItemLocationCore(item.Children, itemId, chain);
                chain.RemoveAt(chain.Count - 1);
                if (found != null) return found;
            }
        }

        return null;
    }

    /// <summary>
    /// 计算一个条目的子树高度（普通条目为 0，空子组为 1，嵌套子组递增）。
    /// </summary>
    public static int GetSubtreeGroupDepth(FenceItem item)
    {
        if (!item.IsGroup) return 0;
        if (item.Children == null || item.Children.Count == 0) return 1;

        int maxChildDepth = 0;
        for (int i = 0; i < item.Children.Count; i++)
        {
            int d = GetSubtreeGroupDepth(item.Children[i]);
            if (d > maxChildDepth) maxChildDepth = d;
        }
        return 1 + maxChildDepth;
    }

    /// <summary>
    /// 检查某个条目是否可以移入指定目标子组（防自环、防移入自身后代、防超过最大嵌套深度）。
    /// </summary>
    public static bool CanMoveIntoGroup(
        List<FenceItem> rootItems,
        string sourceItemId,
        string targetGroupId,
        int maxDepth = MaxGroupDepth)
    {
        if (string.IsNullOrWhiteSpace(sourceItemId) ||
            string.IsNullOrWhiteSpace(targetGroupId) ||
            string.Equals(sourceItemId, targetGroupId, StringComparison.Ordinal))
        {
            return false;
        }

        var src = FindItemLocation(rootItems, sourceItemId);
        var dst = FindItemLocation(rootItems, targetGroupId);
        if (src == null || dst == null || !dst.Value.Item.IsGroup)
            return false;

        // 已经在目标子组的直接子项中则无需重复移动
        if (ReferenceEquals(src.Value.ParentList, dst.Value.Item.Children))
            return false;

        // 若源本身是子组，不能拖进画布子围栏、不能拖进自己或后代子组，且合并后总深度不得超过上限
        if (src.Value.Item.IsGroup)
        {
            if (dst.Value.Item.HasCanvasBounds)
                return false;
            if (dst.Value.AncestorChain.Any(a => string.Equals(a.Id, sourceItemId, StringComparison.Ordinal)))
                return false;

            int targetGroupDepth = dst.Value.AncestorChain.Count + 1;
            int sourceSubtreeDepth = GetSubtreeGroupDepth(src.Value.Item);
            if (targetGroupDepth + sourceSubtreeDepth > maxDepth)
                return false;
        }

        return true;
    }

    /// <summary>
    /// 在指定条目列表内创建新的虚拟子组。
    /// </summary>
    public static FenceItem CreateGroup(List<FenceItem> targetList, string title, IEnumerable<FenceItem>? initialChildren = null)
    {
        var group = new FenceItem
        {
            Kind = FenceItemKind.Group,
            DisplayName = string.IsNullOrWhiteSpace(title) ? "新建子组" : title.Trim(),
            TargetPath = string.Empty,
            IsDirectory = false,
            Children = initialChildren != null ? initialChildren.ToList() : []
        };
        targetList.Add(group);
        return group;
    }

    /// <summary>
    /// 把框选的条目（可来自不同嵌套分区）收纳进一个新建虚拟子组（右键画框）：
    /// 新子组建在所有被选条目的最近公共层级，插入到第一个被选条目（或其所在分区）的位置，条目按树中先后顺序排列；
    /// 收纳后会超过嵌套上限的子组原位保留并计入 SkippedCount。
    /// 没有选中条目时在 emptyTargetGroupId 指定的分区（null 为根目录）末尾创建空子组。
    /// 目标层级已达嵌套上限时返回 null，不做任何修改。只改围栏配置，绝不触碰磁盘文件。
    /// </summary>
    public static (FenceItem? Group, int MovedCount, int SkippedCount) CreateGroupFromItems(
        List<FenceItem> rootItems,
        IEnumerable<string> itemIds,
        string title,
        string? emptyTargetGroupId = null,
        int maxDepth = MaxGroupDepth)
    {
        var idSet = new HashSet<string>(itemIds.Where(id => !string.IsNullOrEmpty(id)), StringComparer.Ordinal);

        // 按树的先序遍历顺序收集被选条目；祖先已被选中的条目随祖先一起移动，不单独处理
        var located = new List<(FenceItem Item, List<FenceItem> ParentList, List<FenceItem> Chain)>();
        CollectSelectedInTreeOrder(rootItems, idSet, [], located);

        List<FenceItem> targetList;
        List<FenceItem> targetChain;
        if (located.Count == 0)
        {
            if (!string.IsNullOrEmpty(emptyTargetGroupId) &&
                FindItemLocation(rootItems, emptyTargetGroupId) is { Item.IsGroup: true } host)
            {
                targetList = host.Item.Children ??= [];
                targetChain = [.. host.AncestorChain, host.Item];
            }
            else
            {
                targetList = rootItems;
                targetChain = [];
            }
        }
        else
        {
            // 最近公共层级 = 所有祖先链的公共前缀
            int prefix = located[0].Chain.Count;
            foreach (var (_, _, chain) in located)
            {
                int k = 0;
                while (k < prefix && k < chain.Count && ReferenceEquals(chain[k], located[0].Chain[k])) k++;
                prefix = k;
            }
            targetChain = located[0].Chain.Take(prefix).ToList();
            targetList = prefix == 0 ? rootItems : (targetChain[^1].Children ??= []);
        }

        int levelDepth = targetChain.Count;
        if (levelDepth >= maxDepth)
            return (null, 0, 0);

        int insertAt = targetList.Count;
        if (located.Count > 0)
        {
            var first = located[0];
            var representative = first.Chain.Count == levelDepth ? first.Item : first.Chain[levelDepth];
            int idx = targetList.IndexOf(representative);
            if (idx >= 0) insertAt = idx;
        }

        int newGroupDepth = levelDepth + 1;
        var movable = new List<FenceItem>(located.Count);
        int skipped = 0;
        foreach (var (item, parentList, _) in located)
        {
            if (item.IsGroup && newGroupDepth + GetSubtreeGroupDepth(item) > maxDepth)
            {
                skipped++;
                continue;
            }
            parentList.Remove(item);
            movable.Add(item);
        }

        var group = new FenceItem
        {
            Kind = FenceItemKind.Group,
            DisplayName = string.IsNullOrWhiteSpace(title) ? "新建子组" : title.Trim(),
            TargetPath = string.Empty,
            IsDirectory = false,
            Children = movable
        };
        targetList.Insert(Math.Clamp(insertAt, 0, targetList.Count), group);
        return (group, movable.Count, skipped);
    }

    private static void CollectSelectedInTreeOrder(
        List<FenceItem> list,
        HashSet<string> idSet,
        List<FenceItem> chain,
        List<(FenceItem Item, List<FenceItem> ParentList, List<FenceItem> Chain)> sink)
    {
        foreach (var item in list)
        {
            if (item == null) continue;
            if (idSet.Contains(item.Id))
            {
                sink.Add((item, list, chain.ToList()));
                continue; // 子树随该条目整体移动
            }
            if (item.IsGroup && item.Children != null)
            {
                chain.Add(item);
                CollectSelectedInTreeOrder(item.Children, idSet, chain, sink);
                chain.RemoveAt(chain.Count - 1);
            }
        }
    }

    /// <summary>
    /// 把条目移动到另一条目之前（可跨嵌套分区）：用于拖拽图标到某图标上重排。
    /// 目标位于自身子树内、或会超过嵌套上限时拒绝；同列表内等价于 <see cref="ReorderItem"/>。
    /// </summary>
    public static bool MoveItemToPositionOf(
        List<FenceItem> rootItems,
        string itemId,
        string targetItemId,
        int maxDepth = MaxGroupDepth)
    {
        if (string.IsNullOrWhiteSpace(itemId) || string.Equals(itemId, targetItemId, StringComparison.Ordinal))
            return false;

        var src = FindItemLocation(rootItems, itemId);
        var dst = FindItemLocation(rootItems, targetItemId);
        if (src == null || dst == null) return false;

        if (ReferenceEquals(src.Value.ParentList, dst.Value.ParentList))
        {
            int targetIndex = dst.Value.ParentList.IndexOf(dst.Value.Item);
            return ReorderItem(dst.Value.ParentList, itemId, targetIndex);
        }

        if (src.Value.Item.IsGroup)
        {
            if (dst.Value.AncestorChain.Any(a => a.HasCanvasBounds || string.Equals(a.Id, itemId, StringComparison.Ordinal)))
                return false;
            if (dst.Value.AncestorChain.Count + GetSubtreeGroupDepth(src.Value.Item) > maxDepth)
                return false;
        }
        else if (ContainsPath(dst.Value.ParentList, src.Value.Item.TargetPath, recursive: false))
        {
            return false;
        }

        src.Value.ParentList.Remove(src.Value.Item);
        int insertAt = dst.Value.ParentList.IndexOf(dst.Value.Item);
        dst.Value.ParentList.Insert(Math.Max(0, insertAt), src.Value.Item);
        return true;
    }

    /// <summary>
    /// 将同一围栏内的任意条目（普通条目或子组）无损移入目标子组。
    /// </summary>
    public static bool MoveItemIntoGroup(
        List<FenceItem> rootItems,
        string sourceItemId,
        string targetGroupId,
        int maxDepth = MaxGroupDepth)
    {
        if (!CanMoveIntoGroup(rootItems, sourceItemId, targetGroupId, maxDepth))
            return false;

        var src = FindItemLocation(rootItems, sourceItemId);
        var dst = FindItemLocation(rootItems, targetGroupId);
        if (src == null || dst == null || !dst.Value.Item.IsGroup)
            return false;

        var moving = src.Value.Item;
        var targetChildren = dst.Value.Item.Children ??= [];

        src.Value.ParentList.Remove(moving);
        if (moving.IsGroup || !ContainsPath(targetChildren, moving.TargetPath, recursive: false))
        {
            targetChildren.Add(moving);
        }
        return true;
    }

    /// <summary>
    /// 将条目移出到目标父级列表（例如从子组移回上一级或根目录）。
    /// targetAncestorGroupId 为 null 时表示移至围栏根目录。
    /// </summary>
    public static bool MoveItemToTargetLevel(
        List<FenceItem> rootItems,
        string itemId,
        string? targetAncestorGroupId,
        int maxDepth = MaxGroupDepth)
    {
        var src = FindItemLocation(rootItems, itemId);
        if (src == null) return false;

        List<FenceItem> destinationList;
        int destinationDepth;
        if (string.IsNullOrWhiteSpace(targetAncestorGroupId))
        {
            destinationList = rootItems;
            destinationDepth = 0;
        }
        else
        {
            var dst = FindItemLocation(rootItems, targetAncestorGroupId);
            if (dst == null || !dst.Value.Item.IsGroup) return false;
            if (src.Value.Item.IsGroup)
            {
                if (dst.Value.Item.HasCanvasBounds ||
                    string.Equals(src.Value.Item.Id, targetAncestorGroupId, StringComparison.Ordinal) ||
                    dst.Value.AncestorChain.Any(a => a.HasCanvasBounds || string.Equals(a.Id, itemId, StringComparison.Ordinal)))
                {
                    return false;
                }
            }
            destinationList = dst.Value.Item.Children ??= [];
            destinationDepth = dst.Value.AncestorChain.Count + 1;
        }

        if (ReferenceEquals(src.Value.ParentList, destinationList))
            return false;

        if (src.Value.Item.IsGroup && destinationDepth + GetSubtreeGroupDepth(src.Value.Item) > maxDepth)
            return false;

        var moving = src.Value.Item;
        src.Value.ParentList.Remove(moving);
        if (moving.IsGroup || !ContainsPath(destinationList, moving.TargetPath, recursive: false))
        {
            destinationList.Add(moving);
        }
        return true;
    }

    /// <summary>
    /// 无损解散子组：将该子组的直接子项原位释放到父列表中，并移除子组外壳（绝不丢失条目或操作磁盘文件）。
    /// </summary>
    public static bool Ungroup(List<FenceItem> parentList, string groupId)
    {
        int idx = parentList.FindIndex(i => i != null && i.IsGroup && string.Equals(i.Id, groupId, StringComparison.Ordinal));
        if (idx < 0) return false;

        var group = parentList[idx];
        var children = group.Children ?? [];
        parentList.RemoveAt(idx);

        int insertAt = idx;
        for (int i = 0; i < children.Count; i++)
        {
            var child = children[i];
            if (child == null) continue;
            if (!child.IsGroup && ContainsPath(parentList, child.TargetPath, recursive: false))
                continue;

            parentList.Insert(insertAt++, child);
        }
        return true;
    }

    /// <summary>
    /// 检测条目指向的本地文件或文件夹是否已失效（网址与虚拟子组始终视为有效）。
    /// </summary>
    public static bool IsMissingLocalTarget(FenceItem item)
    {
        if (item.IsGroup) return false;
        if (string.IsNullOrWhiteSpace(item.TargetPath)) return true;
        if (IsWebUrl(item.TargetPath)) return false;
        return !File.Exists(item.TargetPath) && !Directory.Exists(item.TargetPath);
    }

    /// <summary>
    /// 递归从自定义围栏条目树中移除所有失效的本地条目（绝不操作磁盘文件，保留虚拟子组本身），返回移除数量。
    /// </summary>
    public static int RemoveMissingItems(List<FenceItem> items)
    {
        int removed = 0;
        for (int i = items.Count - 1; i >= 0; i--)
        {
            var item = items[i];
            if (item == null)
            {
                items.RemoveAt(i);
                continue;
            }

            if (item.IsGroup)
            {
                if (item.Children != null)
                {
                    removed += RemoveMissingItems(item.Children);
                }
            }
            else if (IsMissingLocalTarget(item))
            {
                items.RemoveAt(i);
                removed++;
            }
        }
        return removed;
    }

    /// <summary>
    /// 在围栏当前范围按关键词（匹配显示名称、文件名或扩展名，不区分大小写）即时过滤条目；
    /// 非空查询时同时递归检索子组内部条目，让用户在根目录也能直接搜出子组内文件。
    /// </summary>
    public static List<FenceItem> FilterItems(IReadOnlyList<FenceItem> items, string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return items is List<FenceItem> list ? list : items.ToList();

        string q = query.Trim();
        var filtered = new List<FenceItem>(Math.Min(items.Count, 32));
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        FilterRecursive(items, q, filtered, seenIds);
        return filtered;
    }

    private static void FilterRecursive(
        IReadOnlyList<FenceItem> items,
        string query,
        List<FenceItem> sink,
        HashSet<string> seenIds)
    {
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item == null) continue;

            if (MatchesQuery(item, query) && seenIds.Add(item.Id))
            {
                sink.Add(item);
            }

            if (item.IsGroup && item.Children is { Count: > 0 })
            {
                FilterRecursive(item.Children, query, sink, seenIds);
            }
        }
    }

    public static bool MatchesQuery(FenceItem item, string query)
    {
        if (!string.IsNullOrEmpty(item.DisplayName) &&
            item.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase))
            return true;

        if (item.IsGroup)
            return false;

        if (!string.IsNullOrEmpty(item.TargetPath))
        {
            if (IsWebUrl(item.TargetPath))
                return item.TargetPath.Contains(query, StringComparison.OrdinalIgnoreCase);

            string fileName = Path.GetFileName(item.TargetPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!string.IsNullOrEmpty(fileName) &&
                fileName.Contains(query, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>
    /// 对自定义围栏条目按指定维度生成展示顺序；Manual 模式严格保留用户手动排位，自动排序下虚拟子组优先置顶。
    /// </summary>
    public static List<FenceItem> SortCustomItems(
        IReadOnlyList<FenceItem> items,
        FenceSortMode sortMode,
        bool descending) => SortCustomItems(items, sortMode, descending, CancellationToken.None);

    internal static List<FenceItem> SortCustomItems(
        IReadOnlyList<FenceItem> items, FenceSortMode sortMode, bool descending, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (sortMode == FenceSortMode.Manual || items.Count <= 1)
            return items.ToList();

        DateTime Modified(FenceItem item)
        {
            token.ThrowIfCancellationRequested();
            return SafeGetLastWriteUtc(item);
        }
        long Size(FenceItem item)
        {
            token.ThrowIfCancellationRequested();
            return SafeGetFileSize(item);
        }

        var byGroupAndFolder = items
            .OrderByDescending(i => { token.ThrowIfCancellationRequested(); return i.IsGroup; })
            .ThenByDescending(i => i.IsDirectory);

        return sortMode switch
        {
            FenceSortMode.ModifiedDate => (descending
                ? byGroupAndFolder.ThenByDescending(Modified).ThenBy(i => i.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                : byGroupAndFolder.ThenBy(Modified).ThenBy(i => i.DisplayName, StringComparer.CurrentCultureIgnoreCase)).ToList(),

            FenceSortMode.Extension => (descending
                ? byGroupAndFolder.ThenByDescending(GetSortExtension, StringComparer.OrdinalIgnoreCase).ThenByDescending(i => i.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                : byGroupAndFolder.ThenBy(GetSortExtension, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.DisplayName, StringComparer.CurrentCultureIgnoreCase)).ToList(),

            FenceSortMode.Size => (descending
                ? byGroupAndFolder.ThenByDescending(Size).ThenBy(i => i.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                : byGroupAndFolder.ThenBy(Size).ThenBy(i => i.DisplayName, StringComparer.CurrentCultureIgnoreCase)).ToList(),

            _ => (descending
                ? byGroupAndFolder.ThenByDescending(i => i.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                : byGroupAndFolder.ThenBy(i => i.DisplayName, StringComparer.CurrentCultureIgnoreCase)).ToList()
        };
    }

    /// <summary>
    /// 同围栏同层级内拖拽重排：将指定 itemId 移动到 targetIndex 位置。
    /// </summary>
    public static bool ReorderItem(List<FenceItem> items, string itemId, int targetIndex)
    {
        if (items.Count <= 1 || string.IsNullOrWhiteSpace(itemId))
            return false;

        int sourceIndex = items.FindIndex(i => string.Equals(i.Id, itemId, StringComparison.Ordinal));
        if (sourceIndex < 0)
            return false;

        int clampedTarget = Math.Clamp(targetIndex, 0, items.Count - 1);
        if (sourceIndex == clampedTarget)
            return false;

        var moving = items[sourceIndex];
        items.RemoveAt(sourceIndex);
        items.Insert(clampedTarget, moving);
        return true;
    }

    private static string GetSortExtension(FenceItem item)
    {
        if (item.IsGroup || item.IsDirectory) return string.Empty;
        if (IsWebUrl(item.TargetPath)) return ".url";
        try { return Path.GetExtension(item.TargetPath) ?? string.Empty; }
        catch { return string.Empty; }
    }

    private static DateTime SafeGetLastWriteUtc(FenceItem item)
    {
        if (item.IsGroup || string.IsNullOrWhiteSpace(item.TargetPath) || IsWebUrl(item.TargetPath))
            return DateTime.MinValue;
        try
        {
            if (File.Exists(item.TargetPath)) return File.GetLastWriteTimeUtc(item.TargetPath);
            if (Directory.Exists(item.TargetPath)) return Directory.GetLastWriteTimeUtc(item.TargetPath);
        }
        catch { }
        return DateTime.MinValue;
    }

    private static long SafeGetFileSize(FenceItem item)
    {
        if (item.IsGroup || item.IsDirectory || string.IsNullOrWhiteSpace(item.TargetPath) || IsWebUrl(item.TargetPath))
            return 0;
        try
        {
            var fi = new FileInfo(item.TargetPath);
            return fi.Exists ? fi.Length : 0;
        }
        catch { return 0; }
    }
}
