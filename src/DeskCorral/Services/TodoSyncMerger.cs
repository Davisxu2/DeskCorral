using System.Security.Cryptography;
using System.Text;
using DeskCorral.Models;

namespace DeskCorral.Services;

/// <param name="RecordedLocalChanges">本次用掉了传入的修改编号，下次要换新编号。</param>
/// <param name="ChecklistChanged">本机清单被改动，需要保存并刷新界面。</param>
public sealed record TodoSyncResult(TodoSyncList List, bool RecordedLocalChanges, bool ChecklistChanged);

/// <summary>
/// 待办同步的合并规则（不接触文件、时钟和界面）。
/// <see cref="Merge"/> 与顺序无关、可重复执行：冲突的写法全部保留，显示哪一条由 <see cref="ToChecklist"/> 从合并结果推算。
/// </summary>
public static class TodoSyncMerger
{
    public const string ConflictSuffix = "（同步冲突）";

    public static TodoSyncList Merge(TodoSyncList first, TodoSyncList second) =>
        first with { Items = MergeItems(first.Items, second.Items) };

    /// <summary>合并结果对应的待办清单；内容有冲突的待办会多出带 <see cref="ConflictSuffix"/> 的条目。</summary>
    public static List<MemoChecklistItem> ToChecklist(TodoSyncList list) =>
        SplitConflicts(list.Items).Where(item => !IsDeleted(item)).Select(ToChecklistItem).ToList();

    /// <summary>这份清单里出现过的、指定电脑的最大修改编号。</summary>
    public static long HighestNumberOf(TodoSyncList list, string deviceId) =>
        list.Items.SelectMany(SeenByFields).Select(seen => seen.GetValueOrDefault(deviceId)).DefaultIfEmpty().Max();

    /// <summary>
    /// 记录本机修改、合并其他电脑的记录、更新本机清单，三步一次完成。
    /// 中间不能插入其他操作，否则新收到的待办会被误判为删除，或盖掉刚输入的内容。
    /// </summary>
    public static TodoSyncResult Synchronize(
        TodoSyncList list,
        List<MemoChecklistItem> checklist,
        IEnumerable<TodoSyncList> others,
        TodoSyncStamp stamp)
    {
        var recorded = RecordLocalChanges(list, checklist, stamp);
        var merged = others.Aggregate(recorded, Merge);
        return new TodoSyncResult(merged, !ReferenceEquals(recorded, list), ApplyTo(checklist, merged));
    }

    /// <summary>
    /// 比较本机清单和上次的同步记录，把本机的新增、修改和删除记为一次修改。没有变化时返回原对象。
    /// </summary>
    private static TodoSyncList RecordLocalChanges(
        TodoSyncList list,
        IReadOnlyList<MemoChecklistItem> checklist,
        TodoSyncStamp stamp)
    {
        var items = SplitConflicts(list.Items);
        bool changed = false;

        foreach (var local in checklist)
        {
            int index = items.FindIndex(item => item.Id == local.Id);
            if (index < 0)
            {
                if (IsBlank(local)) continue;
                items.Add(WriteDifferences(new TodoSyncItem { Id = local.Id }, local, stamp));
                changed = true;
                continue;
            }

            var updated = WriteDifferences(items[index], local, stamp);
            if (ReferenceEquals(updated, items[index])) continue;
            items[index] = updated;
            changed = true;
        }

        var localIds = checklist.Select(local => local.Id).ToHashSet(StringComparer.Ordinal);
        for (int i = 0; i < items.Count; i++)
        {
            if (localIds.Contains(items[i].Id) || IsDeleted(items[i])) continue;
            items[i] = items[i] with
            {
                DeletedAfterSeeing = SeenByFields(items[i]).Aggregate(items[i].DeletedAfterSeeing, MergeSeen),
                DeletedContent = items[i].Content.Writes
            };
            changed = true;
        }

        return changed ? list with { Items = items } : list;
    }

    /// <summary>
    /// 首次合并：本机和同步清单里的待办全部保留，不产生删除。
    /// 内容和完成状态都相同的待办视为同一条，本机沿用同步清单的 ID。
    /// </summary>
    public static TodoSyncResult Join(
        TodoSyncList list,
        List<MemoChecklistItem> checklist,
        TodoSyncStamp stamp)
    {
        AdoptMatchingIds(ToChecklist(list), checklist);

        var items = SplitConflicts(list.Items);
        foreach (var local in checklist)
        {
            int index = items.FindIndex(item => item.Id == local.Id);
            if (index < 0)
            {
                if (!IsBlank(local))
                    items.Add(WriteDifferences(new TodoSyncItem { Id = local.Id }, local, stamp));
            }
            else if (IsDeleted(items[index]))
            {
                items[index] = WriteDifferences(items[index], local, stamp);
            }
            else
            {
                items[index] = JoinItem(items[index], local, stamp);
            }
        }
        var joined = list with { Items = items };
        return new TodoSyncResult(joined, RecordedLocalChanges: true, ApplyTo(checklist, joined));
    }

    /// <summary>
    /// 让本机清单与合并结果一致：保留本机顺序，新收到的排在末尾。返回是否有改动。
    /// </summary>
    private static bool ApplyTo(List<MemoChecklistItem> checklist, TodoSyncList list)
    {
        var mergedById = ToChecklist(list).ToDictionary(item => item.Id, StringComparer.Ordinal);
        var syncedIds = list.Items.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        // 本机修改都已记录，所以合并结果里没有的条目要么在别处删了，要么是已失效的冲突副本
        bool changed = checklist.RemoveAll(local =>
            !mergedById.ContainsKey(local.Id) && (syncedIds.Contains(local.Id) || !IsBlank(local))) > 0;

        foreach (var local in checklist)
        {
            if (!mergedById.Remove(local.Id, out var merged) || HasSameValues(local, merged)) continue;

            // “是否已提醒”由各台电脑自己记，只有提醒时间变了才重新提醒
            if (local.ReminderAt != merged.ReminderAt)
                local.ReminderNotified = false;
            local.Text = merged.Text;
            local.DueDate = merged.DueDate;
            local.ReminderAt = merged.ReminderAt;
            local.IsCompleted = merged.IsCompleted;
            local.IsPinned = merged.IsPinned;
            local.Priority = merged.Priority;
            changed = true;
        }

        checklist.AddRange(mergedById.Values);
        return changed || mergedById.Count > 0;
    }

    private static List<TodoSyncItem> MergeItems(IEnumerable<TodoSyncItem> first, IEnumerable<TodoSyncItem> second)
    {
        var merged = first.ToList();
        var indexById = merged.Select((item, index) => (item.Id, index))
            .ToDictionary(entry => entry.Id, entry => entry.index, StringComparer.Ordinal);
        foreach (var item in second)
        {
            if (indexById.TryGetValue(item.Id, out int index))
                merged[index] = MergeItem(merged[index], item);
            else
                merged.Add(item);
        }
        return merged;
    }

    private static TodoSyncItem MergeItem(TodoSyncItem first, TodoSyncItem second)
    {
        var content = MergeField(first.Content, second.Content);
        return new TodoSyncItem
        {
            Id = first.Id,
            Content = content,
            ContentSplitIntoCopies = first.ContentSplitIntoCopies
                .Union(second.ContentSplitIntoCopies)
                .Where(content.Writes.Contains)
                .ToList(),
            IsCompleted = MergeField(first.IsCompleted, second.IsCompleted),
            IsPinned = MergeField(first.IsPinned, second.IsPinned),
            Priority = MergeField(first.Priority, second.Priority),
            DeletedAfterSeeing = MergeSeen(first.DeletedAfterSeeing, second.DeletedAfterSeeing),
            DeletedContent = first.DeletedContent.Union(second.DeletedContent).Where(content.Writes.Contains).ToList()
        };
    }

    /// <summary>对方看过却没有保留的写法，就是对方已经替换掉的旧值；其余写法都留下。</summary>
    private static TodoSyncField<T> MergeField<T>(TodoSyncField<T> first, TodoSyncField<T> second) => new()
    {
        Writes = KeepWritesNotReplacedBy(first, second)
            .Concat(KeepWritesNotReplacedBy(second, first))
            // 整机还原可能复用编号。同编号的不同写法也要保留，并固定显示顺序。
            .Distinct()
            .OrderBy(write => write.Stamp.DeviceId, StringComparer.Ordinal)
            .ThenBy(write => write.Stamp.Number)
            .ThenBy(write => (write.Value as TodoSyncContent)?.Text, StringComparer.Ordinal)
            .ThenBy(write => (write.Value as TodoSyncContent)?.DueDate, StringComparer.Ordinal)
            .ThenBy(write => (write.Value as TodoSyncContent)?.ReminderAt, StringComparer.Ordinal)
            .ToList(),
        Seen = MergeSeen(first.Seen, second.Seen)
    };

    private static IEnumerable<TodoSyncWrite<T>> KeepWritesNotReplacedBy<T>(TodoSyncField<T> source, TodoSyncField<T> other) =>
        source.Writes.Where(write =>
            write.Stamp.Number > other.Seen.GetValueOrDefault(write.Stamp.DeviceId) ||
            other.Writes.Any(kept => kept.Stamp == write.Stamp));

    private static Dictionary<string, long> MergeSeen(Dictionary<string, long> first, Dictionary<string, long> second)
    {
        var merged = new Dictionary<string, long>(first);
        foreach (var (deviceId, number) in second)
            merged[deviceId] = Math.Max(number, merged.GetValueOrDefault(deviceId));
        return merged;
    }

    private static Dictionary<string, long>[] SeenByFields(TodoSyncItem item) =>
        [item.Content.Seen, .. SeenByStatusFields(item)];

    private static Dictionary<string, long>[] SeenByStatusFields(TodoSyncItem item) =>
        [item.IsCompleted.Seen, item.IsPinned.Seen, item.Priority.Seen];

    /// <summary>删除后没有新修改才算已删除；已拆成独立待办的新内容由副本保留，不会让原待办恢复。</summary>
    private static bool IsDeleted(TodoSyncItem item) =>
        item.DeletedAfterSeeing.Count > 0 &&
        RemainingContent(item).All(item.DeletedContent.Contains) &&
        SeenByStatusFields(item).All(seen => seen.All(entry => WasSeenBeforeDeletion(item, entry.Key, entry.Value)));

    private static bool WasSeenBeforeDeletion(TodoSyncItem item, string deviceId, long number) =>
        number <= item.DeletedAfterSeeing.GetValueOrDefault(deviceId);

    /// <summary>
    /// 还留在原待办里的内容写法。几台电脑各留了不同的一条时，合起来就全部拆出了，这时仍看全部写法，宁可多一条也不丢。
    /// </summary>
    private static List<TodoSyncWrite<TodoSyncContent>> RemainingContent(TodoSyncItem item)
    {
        var notSplit = item.Content.Writes.Except(item.ContentSplitIntoCopies).ToList();
        return notSplit.Count > 0 ? notSplit : item.Content.Writes;
    }

    /// <summary>
    /// 要显示的内容写法，第一条留在原待办，其余不同的要拆成独立待办：
    /// 删除之后又有新内容时只看新内容，不让已删的文字跟着回来；只是勾选等状态有新修改时，恢复删除前的最新内容。
    /// </summary>
    private static List<TodoSyncWrite<TodoSyncContent>> VisibleContent(TodoSyncItem item)
    {
        var remaining = RemainingContent(item);
        var writtenAfterDeletion = remaining.Except(item.DeletedContent).ToList();
        return writtenAfterDeletion.Count > 0 ? writtenAfterDeletion : remaining;
    }

    /// <summary>
    /// 内容有几种写法时，编号最小的留在原待办，其余拆成独立待办。
    /// 新待办的 ID 由原 ID 和内容算出，各台电脑拆出的是同一条，不会越合并越多。
    /// </summary>
    private static List<TodoSyncItem> SplitConflicts(IEnumerable<TodoSyncItem> source)
    {
        var items = source.ToList();
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (IsDeleted(item)) continue;

            var conflicts = VisibleContent(item).GroupBy(write => write.Value).Skip(1)
                .Where(version => version.Any(write => !item.ContentSplitIntoCopies.Contains(write)))
                .ToList();
            if (conflicts.Count == 0) continue;

            items[i] = item with
            {
                ContentSplitIntoCopies =
                    [.. item.ContentSplitIntoCopies, .. conflicts.SelectMany(version => version)]
            };
            foreach (var version in conflicts)
            {
                var copy = CreateConflictCopy(item.Id, version);
                int existing = items.FindIndex(other => other.Id == copy.Id);
                if (existing < 0)
                {
                    items.Add(copy);
                    continue;
                }
                items[existing] = MergeItem(items[existing], copy);
                // 前面已检查过的条目可能因此出现新冲突，退回去重新拆分
                i = Math.Min(i, existing - 1);
            }
        }
        return items;
    }

    private static TodoSyncItem CreateConflictCopy(string itemId, IGrouping<TodoSyncContent, TodoSyncWrite<TodoSyncContent>> version)
    {
        // 拆出的写法另用一套编号。沿用原编号的话，副本改过或删过后又来同样内容的冲突，会被误认为已经看过而丢掉
        TodoSyncStamp StampForCopy(TodoSyncStamp stamp) => stamp with { DeviceId = $"{itemId}/{stamp.DeviceId}" };

        var content = version.Key;
        if (!content.Text.EndsWith(ConflictSuffix, StringComparison.Ordinal))
            content = content with { Text = content.Text + ConflictSuffix };

        byte[] identity = Encoding.UTF8.GetBytes(
            string.Join('\u001F', itemId, content.Text, content.DueDate, content.ReminderAt));
        return new TodoSyncItem
        {
            Id = Convert.ToHexStringLower(SHA256.HashData(identity))[..32],
            Content = new TodoSyncField<TodoSyncContent>
            {
                Writes = version.Select(write => new TodoSyncWrite<TodoSyncContent>(StampForCopy(write.Stamp), content)).ToList(),
                Seen = version.Select(write => StampForCopy(write.Stamp))
                    .GroupBy(stamp => stamp.DeviceId)
                    .ToDictionary(group => group.Key, group => group.Max(stamp => stamp.Number))
            }
        };
    }

    private static void AdoptMatchingIds(List<MemoChecklistItem> merged, IReadOnlyList<MemoChecklistItem> checklist)
    {
        var localIds = checklist.Select(local => local.Id).ToHashSet(StringComparer.Ordinal);
        var unmatched = merged.Where(item => !localIds.Contains(item.Id)).ToList();
        var mergedIds = merged.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);

        foreach (var local in checklist.Where(local => !mergedIds.Contains(local.Id)))
        {
            var match = unmatched.Find(item =>
                ContentOf(item) == ContentOf(local) && item.IsCompleted == local.IsCompleted);
            if (match == null) continue;
            local.Id = match.Id;
            unmatched.Remove(match);
        }
    }

    /// <summary>同一条待办在两边都有、但不知道谁先谁后：内容不同就都留，状态取不容易漏办的一边。</summary>
    private static TodoSyncItem JoinItem(TodoSyncItem item, MemoChecklistItem local, TodoSyncStamp stamp)
    {
        var current = ToChecklistItem(item);
        if (ContentOf(current) != ContentOf(local))
        {
            // 并发置顶等操作可能使已删内容重新可见。首次加入时把这份可见内容也作为新写法保留。
            if (RemainingContent(item).All(item.DeletedContent.Contains))
                item = item with { Content = Write(item.Content, ContentOf(current), stamp), ContentSplitIntoCopies = [] };
            item = item with
            {
                // 同一台电脑退出后再加入，新编号也不代表看过旧内容。
                Content = MergeField(item.Content, new TodoSyncField<TodoSyncContent>
                {
                    Seen = new() { [stamp.DeviceId] = stamp.Number },
                    Writes = [.. item.Content.Writes, new(stamp, ContentOf(local))]
                })
            };
        }
        if (current.IsCompleted && !local.IsCompleted)
            item = item with { IsCompleted = Write(item.IsCompleted, false, stamp) };
        if (!current.IsPinned && local.IsPinned)
            item = item with { IsPinned = Write(item.IsPinned, true, stamp) };
        if (current.Priority < local.Priority)
            item = item with { Priority = Write(item.Priority, local.Priority, stamp) };
        return item;
    }

    private static TodoSyncItem WriteDifferences(TodoSyncItem item, MemoChecklistItem local, TodoSyncStamp stamp)
    {
        // 已删除的待办重新出现在本机时，内容没变也要记一次修改，否则仍会被当成已删除
        bool isNewOrDeleted = item.Content.Writes.Count == 0 || IsDeleted(item);
        var current = ToChecklistItem(item);
        if (isNewOrDeleted || ContentOf(current) != ContentOf(local))
            item = item with { Content = Write(item.Content, ContentOf(local), stamp), ContentSplitIntoCopies = [] };
        if (current.IsCompleted != local.IsCompleted)
            item = item with { IsCompleted = Write(item.IsCompleted, local.IsCompleted, stamp) };
        if (current.IsPinned != local.IsPinned)
            item = item with { IsPinned = Write(item.IsPinned, local.IsPinned, stamp) };
        if (current.Priority != local.Priority)
            item = item with { Priority = Write(item.Priority, local.Priority, stamp) };
        return item;
    }

    private static TodoSyncField<T> Write<T>(TodoSyncField<T> field, T value, TodoSyncStamp stamp) => new()
    {
        Writes = [new(stamp, value)],
        Seen = MergeSeen(field.Seen, new Dictionary<string, long> { [stamp.DeviceId] = stamp.Number })
    };

    private static MemoChecklistItem ToChecklistItem(TodoSyncItem item)
    {
        var content = VisibleContent(item).FirstOrDefault()?.Value;
        return new MemoChecklistItem
        {
            Id = item.Id,
            Text = content?.Text ?? string.Empty,
            DueDate = content?.DueDate,
            ReminderAt = content?.ReminderAt,
            // 状态冲突时取不容易漏办的一边：未完成、置顶、较高优先级
            IsCompleted = item.IsCompleted.Writes.Count > 0 && item.IsCompleted.Writes.All(write => write.Value),
            IsPinned = item.IsPinned.Writes.Any(write => write.Value),
            Priority = item.Priority.Writes.Select(write => write.Value).DefaultIfEmpty().Max()
        };
    }

    private static TodoSyncContent ContentOf(MemoChecklistItem item) => new(item.Text, item.DueDate, item.ReminderAt);

    private static bool HasSameValues(MemoChecklistItem first, MemoChecklistItem second) =>
        ContentOf(first) == ContentOf(second) &&
        first.IsCompleted == second.IsCompleted &&
        first.IsPinned == second.IsPinned &&
        first.Priority == second.Priority;

    /// <summary>刚按回车新建、还没输入文字的行不参加同步，只留在本机。</summary>
    private static bool IsBlank(MemoChecklistItem local) => string.IsNullOrWhiteSpace(local.Text);
}
