using System.Windows;
using System.Windows.Controls;
using DeskCorral.Models;
using DeskCorral.Services;
using Microsoft.Win32;

namespace DeskCorral.Views;

public partial class SettingsWindow
{
    private string? _selectedSyncFolder;
    private FenceData? SelectedChecklist => (SyncLocal.SelectedItem as ComboBoxItem)?.Tag as FenceData;

    internal void RefreshTodoSync(FenceData? selected = null)
    {
        string? active = _manager.Settings.TodoSyncFolder;
        if (active != null) _selectedSyncFolder = active;
        SyncStop.IsEnabled = active != null && !_manager.SyncingTodos;
        SyncBrowse.Content = active == null ? "选择网盘文件夹…" : "刷新网盘清单";
        SyncFolderText.Text = _selectedSyncFolder ?? "未开启 · 请选择网盘中的专用文件夹";
        SyncStatusText.Text = _manager.SyncingTodos ? "正在同步…" : _manager.TodoSyncStatus;
        selected ??= SelectedChecklist;
        SyncLocal.Items.Clear();
        foreach (var fence in _manager.Settings.Fences.Where(f => f.Kind == FenceKind.Memo && f.MemoMode == MemoMode.Checklist))
        {
            var row = new ComboBoxItem { Tag = fence, Content = $"本机：{fence.Title} · {(fence.TodoSyncLink == null ? "未加入" : "已加入")}" };
            SyncLocal.Items.Add(row);
            if (fence == selected) SyncLocal.SelectedItem = row;
        }
        if (SyncLocal.Items.Count == 0) SyncLocal.Items.Add(new ComboBoxItem { Content = "请先创建待办清单", IsEnabled = false });
        if (SyncLocal.SelectedIndex < 0) SyncLocal.SelectedIndex = 0;
        UpdateSyncActions();
    }

    private void OnSyncSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSyncActions();

    private void UpdateSyncActions()
    {
        bool linked = SelectedChecklist?.TodoSyncLink != null;
        SyncRemote.Visibility = linked || SyncRemote.Items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        SyncApply.Content = linked ? "退出这份同步" : "加入同步";
        SyncApply.IsEnabled = !_manager.SyncingTodos && SelectedChecklist != null &&
            (linked || (_selectedSyncFolder != null && SyncRemote.SelectedItem is ComboBoxItem { IsEnabled: true }));
    }

    private async void OnBrowseSyncFolder(object sender, RoutedEventArgs e)
    {
        var settings = _manager.Settings;
        string? path = settings.TodoSyncFolder;
        if (path == null)
        {
            var dialog = new OpenFolderDialog { Title = "选择网盘中的待办专用文件夹" };
            if (dialog.ShowDialog(this) != true) return;
            path = dialog.FolderName;
        }
        SyncBrowse.IsEnabled = false;
        SyncRemote.Items.Clear();
        try
        {
            var folder = await Task.Run(() => TodoSyncStore.ReadFolder(path));
            if (!IsLoaded || settings != _manager.Settings) return;
            if (folder.HasNewerFormat) throw new TodoSyncException("请升级 DeskCorral 后再同步。");
            if (folder.UnreadableFiles.Count > 0) throw new TodoSyncException("部分文件暂时读不到，请下载完整后重试。");
            _selectedSyncFolder = path;
            SyncRemote.Items.Add(new ComboBoxItem { Content = "新建同步清单" });
            foreach (var list in folder.Files.SelectMany(file => file.Document.Lists).DistinctBy(list => list.Id))
                SyncRemote.Items.Add(new ComboBoxItem { Tag = list.Id, Content = $"合并到：{list.Title} · {list.Id[..Math.Min(8, list.Id.Length)]}" });
            if (folder.Files.Count > 0) SyncRemote.Items.Insert(0, new ComboBoxItem { Content = "请选择新建或合并到已有清单", IsEnabled = false });
            SyncRemote.SelectedIndex = 0;
            RefreshTodoSync();
        }
        catch (Exception ex) { SyncStatusText.Text = ex.Message; }
        finally { SyncBrowse.IsEnabled = true; }
    }

    private async void OnApplySync(object sender, RoutedEventArgs e)
    {
        if (SelectedChecklist is not { } fence) return;
        if (fence.TodoSyncLink != null)
        {
            StopSync(fence);
            return;
        }
        if (_selectedSyncFolder is not { } path || SyncRemote.SelectedItem is not ComboBoxItem { IsEnabled: true } target) return;
        if (!ConfirmDialog.Confirm($"将「{fence.Title}」加入同步（{target.Content}）？\n{path}\n\n清单初始标题、待办、提醒和已删除的内容都会以明文一直留在网盘，第一版不会自动清理。请勿加入敏感清单。每台电脑会各自提醒。\n\n合并前会在本机配置目录的 Backups 中备份完整配置，含密钥。",
            "开启待办同步", owner: this, confirmText: "备份并加入")) return;
        if (_manager.SyncingTodos) { ConfirmDialog.ShowAlert("正在同步，请稍后再试。", "待办同步", owner: this); return; }
        await _manager.SyncTodosAsync(path, fence, target.Tag as string);
    }

    private void OnStopSync(object sender, RoutedEventArgs e) => StopSync(null);

    private void StopSync(FenceData? fence)
    {
        if (!ConfirmDialog.Confirm("本机保留待办，网盘文件和其他电脑不受影响。重新加入时会首次合并。",
            fence == null ? "关闭全部待办同步" : $"退出「{fence.Title}」同步", owner: this, confirmText: "停止同步")) return;
        try
        {
            _manager.StopTodoSync(fence);
            ResetSyncSelection();
        }
        catch (Exception ex) { ConfirmDialog.ShowAlert(ex.Message, "未能完成关闭", owner: this, isError: true); }
    }

    private void ResetSyncSelection()
    {
        _selectedSyncFolder = null;
        SyncRemote.Items.Clear();
        RefreshTodoSync();
    }

    private bool CanRestoreSettings()
    {
        if (!_manager.SyncingTodos) return true;
        ConfirmDialog.ShowAlert("正在同步，请稍后再恢复。", "待办同步", owner: this);
        return false;
    }
}
