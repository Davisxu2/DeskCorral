using System.IO;
using DeskCorral.Models;
using DeskCorral.Views;

namespace DeskCorral.Services;

public sealed partial class FenceManager
{
    private readonly TodoSyncService _todoSync;
    internal bool SyncingTodos => _todoSync.IsSyncing;
    private DateTime? _lastTodoSync;
    private string _todoSyncMessage = "";
    internal string TodoSyncStatus => (_lastTodoSync is { } time ? $"上次同步：{time:G}。" : "") + _todoSyncMessage;

    internal void OpenTodoSyncSettings(FenceData fence)
    {
        OpenSettingsWindow(SettingsSection.System);
        _settingsWindow?.RefreshTodoSync(fence);
    }

    internal void RefreshTodoSyncSettings() => _settingsWindow?.RefreshTodoSync();

    private void ResetTodoSyncStatus()
    {
        _lastTodoSync = null;
        _todoSyncMessage = "";
        _settingsWindow?.RefreshTodoSync();
    }

    internal void StopTodoSync(FenceData? fence)
    {
        if (SyncingTodos) throw new TodoSyncException("正在同步，请稍后再试。");
        if (fence != null) fence.TodoSyncLink = null;
        if (fence == null || Settings.Fences.All(item => item.TodoSyncLink == null))
            _todoSync.TurnOff(Settings);
        ResetTodoSyncStatus();
        try { _storage.SaveNow(Settings); }
        catch
        {
            SaveContent(); // SaveNow 会取消尚未执行的自动保存。
            throw;
        }
    }

    private bool IsEditing(FenceData fence) => _windows.TryGetValue(fence.Id, out var window) && window.IsEditingChecklist;

    // 调用和 await 后的合并都在界面线程；同一轮上传结束前不再启动下一轮。
    internal async Task SyncTodosAsync(string? path = null, FenceData? joining = null, string? listId = null)
    {
        var cycle = _todoSync.RunOnceAsync(() => RunTodoSyncAsync(path, joining, listId));
        if (!cycle.IsCompleted) _settingsWindow?.RefreshTodoSync();
        await cycle;
        if (!_disposed && (joining != null || Settings.TodoSyncFolder != null)) _settingsWindow?.RefreshTodoSync();
    }

    private async Task RunTodoSyncAsync(string? path, FenceData? joining, string? listId)
    {
        var settings = Settings;
        path ??= settings.TodoSyncFolder;
        if (_disposed || path == null) return;
        if (joining == null && settings.Fences.All(fence => fence.TodoSyncLink == null)) return;
        try
        {
            var folder = await Task.Run(() => TodoSyncStore.ReadFolder(path));
            if (_disposed || settings != Settings) return;
            if (joining != null && listId != null && !folder.Files.Any(file => file.Document.Lists.Any(list => list.Id == listId)))
                throw new TodoSyncException("未找到所选同步清单，请刷新后重试。");
            var changed = joining == null
                ? _todoSync.MergeFolder(settings, folder, IsEditing)
                : _todoSync.JoinList(settings, joining, path, listId ?? Guid.NewGuid().ToString("N"), folder, IsEditing);
            foreach (string id in changed)
                if (_windows.TryGetValue(id, out var window)) window.RefreshMemoFromExternal();
            await Task.Run(() => _todoSync.UploadIfChanged(path, folder));
            if (_disposed || settings != Settings) return;
            var warnings = new List<string>();
            var linked = settings.Fences.Where(fence => fence.TodoSyncLink != null).ToList();
            if (linked.GroupBy(fence => fence.TodoSyncLink!.ListId).Any(group => group.Count() > 1))
                warnings.Add("重复关联的清单已暂停，请退出多余关联。");
            if (linked.Any(IsEditing)) warnings.Add("正在输入的清单将在停止输入后同步。");
            if (folder.UnreadableFiles.Count > 0)
                warnings.Add($"暂时读不到：{string.Join("、", folder.UnreadableFiles)}，将自动重试。");
            if (warnings.Count == 0 || changed.Count > 0) _lastTodoSync = DateTime.Now;
            if (folder.Files.Any(file => file.FileName != TodoSyncStore.FileNameFor(file.Document.DeviceId)))
                warnings.Add("已读取网盘冲突副本，原文件保留。");
            _todoSyncMessage = string.Join(" ", warnings);
        }
        catch (Exception ex)
        {
            if (_disposed || settings != Settings) return;
            _todoSyncMessage = ex is DirectoryNotFoundException ? "同步文件夹不存在，已暂停，请检查网盘。" : ex.Message;
            if (ex is IOException or UnauthorizedAccessException) SaveContent();
        }
    }
}
