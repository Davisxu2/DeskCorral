using DeskCorral.Models;

namespace DeskCorral.Services;

/// <summary>同步无法继续，消息直接显示给用户。</summary>
public sealed class TodoSyncException(string message) : Exception(message);

/// <summary>
/// 待办同步流程（不依赖界面）：把网盘文件夹的内容合并进本机待办，并保证中途断掉也不丢、不多。
/// </summary>
/// <param name="saveSettings">立即把配置写到磁盘，失败时抛出异常。</param>
/// <param name="backUpBeforeJoin">首次合并前备份，失败时抛出异常，合并随之取消。</param>
public sealed class TodoSyncService(
    TodoSyncStore store,
    string deviceName,
    Action<AppSettings> saveSettings,
    Action<AppSettings> backUpBeforeJoin)
{
    private TodoSyncDocument? _document;

    /// <summary>忘掉已加载的同步记录。开启、关闭同步或换了整份配置之后调用。</summary>
    public void Reset() => _document = null;

    public bool HasJoined(string listId) => _document?.Lists.Exists(list => list.Id == listId) == true;

    /// <summary>
    /// 把文件夹内容合并进本机待办并保存到本机，返回待办有变化的围栏 ID。必须在修改待办的同一个线程调用。
    /// </summary>
    /// <param name="isBeingEdited">正在输入的围栏这次先跳过。</param>
    public IReadOnlyList<string> MergeFolder(
        AppSettings settings,
        TodoSyncFolder folder,
        Func<FenceData, bool>? isBeingEdited = null)
    {
        if (folder.HasNewerFormat)
            throw new TodoSyncException("其他电脑使用了更新的版本，同步已暂停，请升级 DeskCorral。");

        var document = LoadDocument(settings, folder);
        var lists = document.Lists.ToList();
        var stamp = new TodoSyncStamp(document.DeviceId, document.LastStampNumber + 1);
        bool recordedLocalChanges = false;
        bool backedUp = false;
        var updatedChecklists = new List<(FenceData Fence, List<MemoChecklistItem> Checklist)>();

        foreach (var fence in LinkedFences(settings))
        {
            if (isBeingEdited?.Invoke(fence) == true) continue;

            var others = folder.Files
                .SelectMany(file => file.Document.Lists)
                .Where(list => list.Id == fence.TodoSyncListId)
                .ToList();
            var checklist = CopyWithUniqueIds(fence.MemoChecklist);
            int index = lists.FindIndex(list => list.Id == fence.TodoSyncListId);
            TodoSyncResult result;
            if (index >= 0)
            {
                result = TodoSyncMerger.Synchronize(lists[index], checklist, others, stamp);
                lists[index] = result.List;
            }
            else
            {
                // 缺了某台电脑的数据就首次合并，相同的待办会认不出来而重复
                if (folder.UnreadableFiles.Count > 0) continue;
                if (!backedUp) backUpBeforeJoin(settings);
                backedUp = true;

                var shared = others.Count > 0
                    ? others.Aggregate(TodoSyncMerger.Merge)
                    : new TodoSyncList { Id = fence.TodoSyncListId!, Title = fence.Title };
                result = TodoSyncMerger.Join(shared, checklist, stamp);
                lists.Add(result.List);
            }

            recordedLocalChanges |= result.RecordedLocalChanges;
            bool idsChanged = !checklist.Select(item => item.Id).SequenceEqual(fence.MemoChecklist.Select(item => item.Id));
            if (result.ChecklistChanged || idsChanged)
                updatedChecklists.Add((fence, checklist));
        }

        var updated = document with
        {
            Lists = lists,
            LastStampNumber = recordedLocalChanges ? stamp.Number : document.LastStampNumber
        };
        if (updatedChecklists.Count > 0 || TodoSyncStore.Serialize(updated) != TodoSyncStore.Serialize(document))
            Save(settings, document, updated, updatedChecklists);
        else
            _document = document;
        return updatedChecklists.Select(entry => entry.Fence.Id).ToList();
    }

    /// <summary>本机记录和文件夹里自己的文件不同时才写入，避免电脑之间来回触发。</summary>
    public void UploadIfChanged(string folderPath, TodoSyncFolder folder)
    {
        if (_document is not { Lists.Count: > 0 } document) return;
        var ownFile = folder.Files.FirstOrDefault(file => file.FileName == TodoSyncStore.FileNameFor(document.DeviceId));
        if (ownFile?.DocumentJson != TodoSyncStore.Serialize(document))
            TodoSyncStore.WriteOwnFile(folderPath, document);
    }

    /// <summary>
    /// 保存顺序：准备（旧、新两版同步记录写在一起）→ ① 本机待办 → ② 只留新版同步记录 → ③ 由 <see cref="UploadIfChanged"/> 写网盘。
    /// 断在任何一步，重启后都能按配置里的版本找到与待办内容一致的同步记录。
    /// </summary>
    private void Save(
        AppSettings settings,
        TodoSyncDocument previous,
        TodoSyncDocument updated,
        List<(FenceData Fence, List<MemoChecklistItem> Checklist)> updatedChecklists)
    {
        string? previousRevision = settings.TodoSyncRevision;
        var updatedVersion = new TodoSyncStateVersion(Guid.NewGuid().ToString("N"), updated);
        store.SaveState(previousRevision == null
            ? [updatedVersion]
            : [new TodoSyncStateVersion(previousRevision, previous), updatedVersion]);

        var previousChecklists = updatedChecklists.Select(entry => (entry.Fence, entry.Fence.MemoChecklist)).ToList();
        ReplaceChecklists(updatedChecklists);
        settings.TodoSyncRevision = updatedVersion.Revision;
        try
        {
            saveSettings(settings);
        }
        catch
        {
            ReplaceChecklists(previousChecklists);
            settings.TodoSyncRevision = previousRevision;
            throw;
        }

        _document = updated;
        store.SaveState([updatedVersion]);
    }

    private static void ReplaceChecklists(List<(FenceData Fence, List<MemoChecklistItem> Checklist)> checklists)
    {
        foreach (var (fence, checklist) in checklists)
            fence.MemoChecklist = checklist;
    }

    /// <summary>
    /// 取得本机同步记录。记录丢失、从别的电脑复制过来或比网盘里的旧时，换新的电脑编号并重新首次合并，
    /// 否则新修改会沿用旧编号，被其他电脑当成已经看过而忽略。
    /// </summary>
    private TodoSyncDocument LoadDocument(AppSettings settings, TodoSyncFolder folder)
    {
        var document = _document ?? store.LoadState(settings.TodoSyncRevision);
        if (document != null && document.DeviceName == deviceName && !IsOutdated(document, folder))
            return document;
        return new TodoSyncDocument { DeviceId = Guid.NewGuid().ToString("N"), DeviceName = deviceName };
    }

    private static bool IsOutdated(TodoSyncDocument document, TodoSyncFolder folder) =>
        folder.Files.Select(file => file.Document).Any(other =>
            (other.DeviceId == document.DeviceId && other.LastStampNumber > document.LastStampNumber) ||
            other.Lists.Any(list => TodoSyncMerger.HighestNumberOf(list, document.DeviceId) > document.LastStampNumber));

    private static IEnumerable<FenceData> LinkedFences(AppSettings settings) =>
        settings.Fences
            .Where(fence => fence is { Kind: FenceKind.Memo, MemoMode: MemoMode.Checklist, TodoSyncListId: not null })
            .DistinctBy(fence => fence.TodoSyncListId);

    /// <summary>在副本上合并，保存失败时本机待办保持原样。重复的 ID（只可能来自手工改过的配置）换成新的，避免互相覆盖。</summary>
    private static List<MemoChecklistItem> CopyWithUniqueIds(List<MemoChecklistItem> checklist)
    {
        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        return checklist.Select(item => new MemoChecklistItem
        {
            Id = usedIds.Add(item.Id) ? item.Id : Guid.NewGuid().ToString("N"),
            Text = item.Text,
            IsCompleted = item.IsCompleted,
            IsPinned = item.IsPinned,
            Priority = item.Priority,
            DueDate = item.DueDate,
            ReminderAt = item.ReminderAt,
            ReminderNotified = item.ReminderNotified
        }).ToList();
    }
}
