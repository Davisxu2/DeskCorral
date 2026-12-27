using System.Diagnostics;
using System.IO;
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
    private Task _activeSync = Task.CompletedTask;
    public bool IsSyncing => !_activeSync.IsCompleted;

    /// <summary>由界面线程调用。计时器遇到启动或手动加入时，等待同一轮完成再检查提醒。</summary>
    public Task RunOnceAsync(Func<Task> synchronize) => IsSyncing ? _activeSync : _activeSync = synchronize();

    /// <summary>关闭同步并退出所有清单，本机待办全部留下。以后重新开启时按首次合并处理。</summary>
    public void TurnOff(AppSettings settings)
    {
        _document = null;
        ClearLinks(settings);
    }

    public static void ClearLinks(AppSettings settings)
    {
        settings.TodoSyncFolder = null;
        settings.TodoSyncRevision = null;
        foreach (var fence in settings.Fences)
            fence.TodoSyncLink = null;
    }

    public IReadOnlyList<string> JoinList(AppSettings settings, FenceData fence, string path, string listId,
        TodoSyncFolderContent folder, Func<FenceData, bool> isBeingEdited)
    {
        if (!settings.Fences.Contains(fence) || fence.Kind != FenceKind.Memo || fence.MemoMode != MemoMode.Checklist ||
            fence.TodoSyncLink != null || settings.Fences.Any(other => other.TodoSyncLink?.ListId == listId))
            throw new TodoSyncException("清单已变化或已关联，请重新选择。");
        if (isBeingEdited(fence)) throw new TodoSyncException("请停止输入 10 秒后再加入。");
        if (folder.UnreadableFiles.Count > 0) throw new TodoSyncException("部分文件暂时读不到，请下载完整后再加入。");
        string? previousPath = settings.TodoSyncFolder;
        if (previousPath != null && previousPath != path) throw new TodoSyncException("请先关闭旧文件夹的同步。");
        settings.TodoSyncFolder = path;
        fence.TodoSyncLink = new TodoSyncLink { ListId = listId };
        try
        {
            return MergeFolder(settings, folder, isBeingEdited);
        }
        catch
        {
            fence.TodoSyncLink = null;
            settings.TodoSyncFolder = previousPath;
            throw;
        }
    }

    /// <summary>
    /// 把文件夹内容合并进本机待办并保存到本机，返回待办有变化的围栏 ID。必须在修改待办的同一个线程调用。
    /// </summary>
    /// <param name="isBeingEdited">正在输入的围栏这次先跳过。</param>
    public IReadOnlyList<string> MergeFolder(
        AppSettings settings,
        TodoSyncFolderContent folder,
        Func<FenceData, bool>? isBeingEdited = null)
    {
        if (folder.HasNewerFormat)
            throw new TodoSyncException("其他电脑使用了更新的版本，同步已暂停，请升级 DeskCorral。");

        _document ??= store.LoadState(settings.TodoSyncRevision);
        if (_document != null && folder.UnreadableFiles.Contains(TodoSyncStore.FileNameFor(_document.DeviceId), StringComparer.OrdinalIgnoreCase))
            throw new TodoSyncException("本机的网盘文件暂时读不到，已暂停同步，将自动重试。");
        var document = LoadDocument(folder);
        var lists = document.Lists.ToList();
        var stamp = new TodoSyncStamp(document.DeviceId, document.LastStampNumber + 1);
        bool recordedLocalChanges = false;
        bool backedUp = false;
        var updatedChecklists = new List<(FenceData Fence, List<MemoChecklistItem> Checklist)>();

        var newlyJoined = new List<TodoSyncLink>();
        foreach (var fence in LinkedFences(settings))
        {
            var link = fence.TodoSyncLink!;
            if (isBeingEdited?.Invoke(fence) == true) continue;

            var others = folder.Files
                .SelectMany(file => file.Document.Lists)
                .Where(list => list.Id == link.ListId)
                .ToList();
            var checklist = CopyWithUniqueIds(fence.MemoChecklist);
            int index = lists.FindIndex(list => list.Id == link.ListId);
            TodoSyncResult result;
            if (index >= 0 && link.IsJoined)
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

                // 退出过的清单仍留在本机记录里：其中可能有其他电脑还没收到的修改
                var shared = index >= 0
                    ? lists[index]
                    : new TodoSyncList { Id = link.ListId, Title = others.FirstOrDefault()?.Title ?? fence.Title };
                result = TodoSyncMerger.Join(others.Aggregate(shared, TodoSyncMerger.Merge), checklist, stamp);
                if (index >= 0) lists[index] = result.List;
                else lists.Add(result.List);
                if (!link.IsJoined) newlyJoined.Add(link);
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
        if (updatedChecklists.Count > 0 || newlyJoined.Count > 0 || TodoSyncStore.Serialize(updated) != TodoSyncStore.Serialize(document))
            Save(settings, updated, updatedChecklists, newlyJoined);
        return updatedChecklists.Select(entry => entry.Fence.Id).ToList();
    }

    /// <summary>本机记录和文件夹里自己的文件不同时才写入，避免电脑之间来回触发。</summary>
    public void UploadIfChanged(string folderPath, TodoSyncFolderContent folder)
    {
        if (_document is not { Lists.Count: > 0 } document || document.DeviceName != deviceName || IsOutdated(document, folder)) return;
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
        TodoSyncDocument updated,
        List<(FenceData Fence, List<MemoChecklistItem> Checklist)> updatedChecklists,
        List<TodoSyncLink> newlyJoined)
    {
        string? previousRevision = settings.TodoSyncRevision;
        var updatedVersion = new TodoSyncStateVersion(Guid.NewGuid().ToString("N"), updated);
        store.SaveState(previousRevision == null || _document == null
            ? [updatedVersion]
            : [new TodoSyncStateVersion(previousRevision, _document), updatedVersion]);

        var previousChecklists = updatedChecklists.Select(entry => (entry.Fence, entry.Fence.MemoChecklist)).ToList();
        ReplaceChecklists(updatedChecklists);
        newlyJoined.ForEach(link => link.IsJoined = true);
        settings.TodoSyncRevision = updatedVersion.Revision;
        try
        {
            saveSettings(settings);
        }
        catch
        {
            ReplaceChecklists(previousChecklists);
            newlyJoined.ForEach(link => link.IsJoined = false);
            settings.TodoSyncRevision = previousRevision;
            throw;
        }

        _document = updated;
        try
        {
            store.SaveState([updatedVersion]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 文件里还有旧、新两版记录，配对不受影响，下次保存时再清理
            Trace.TraceWarning("清理待办同步记录失败：{0}", ex.Message);
        }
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
    private TodoSyncDocument LoadDocument(TodoSyncFolderContent folder)
    {
        if (_document != null && _document.DeviceName == deviceName && !IsOutdated(_document, folder))
            return _document;
        return new TodoSyncDocument { DeviceId = Guid.NewGuid().ToString("N"), DeviceName = deviceName };
    }

    private static bool IsOutdated(TodoSyncDocument document, TodoSyncFolderContent folder) =>
        folder.Files.Select(file => file.Document).Any(other =>
            (other.DeviceId == document.DeviceId && other.LastStampNumber > document.LastStampNumber) ||
            other.Lists.Any(list => TodoSyncMerger.HighestNumberOf(list, document.DeviceId) > document.LastStampNumber));

    private static IEnumerable<FenceData> LinkedFences(AppSettings settings) =>
        settings.Fences
            .Where(fence => fence is { Kind: FenceKind.Memo, MemoMode: MemoMode.Checklist, TodoSyncLink: not null })
            // 重复关联时暂停该组，避免两个便签轮流把对方独有的待办当成删除。
            .GroupBy(fence => fence.TodoSyncLink!.ListId)
            .Where(group => group.Count() == 1)
            .Select(group => group.Single());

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
