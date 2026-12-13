using System.IO;
using System.Windows;
using System.Windows.Threading;
using DeskCorral.Models;

namespace DeskCorral.Services;

/// <summary>
/// 负责 GUI 进程的配置防抖自动保存（委托 <see cref="ConfigFileStore"/> 完成纯 JSON 原子持久化），并触发每日自动滚动备份。
/// </summary>
public sealed class StorageService : IDisposable
{
    private readonly ConfigFileStore _store;
    private readonly object _saveLock = new();
    private System.Threading.Timer? _debounceTimer;
    private DispatcherTimer? _uiDebounceTimer;
    private AppSettings? _uiPendingSettings;
    private byte[]? _pendingUtf8Bytes;
    private IReadOnlyList<BackupMemoAssetRef>? _pendingBackupAssetRefs;
    private bool _pendingBackupEnabled;
    private DateOnly _lastAutoBackupDate;
    private volatile bool _disposed;

    public string ConfigPath => _store.ConfigPath;
    public string ConfigDirectory => _store.ConfigDirectory;
    public string AutoBackupDirectory => AppPathResolver.GetAutoBackupDirectory(_store.ConfigDirectory);

    public StorageService(string? customConfigPath = null)
    {
        _store = new ConfigFileStore(customConfigPath);
    }

    public AppSettings Load() => _store.Load();

    /// <summary>
    /// 防抖保存（300ms），在 UI 线程防抖并瞬间拍取不可变 UTF-8 字节快照后交由后台写盘。
    /// </summary>
    public void ScheduleSave(AppSettings settings)
    {
        if (_disposed) return;

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.HasShutdownStarted && dispatcher.CheckAccess())
        {
            _uiPendingSettings = settings;
            if (_uiDebounceTimer == null)
            {
                _uiDebounceTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
                {
                    Interval = TimeSpan.FromMilliseconds(300)
                };
                _uiDebounceTimer.Tick += OnUiDebounceTick;
            }
            _uiDebounceTimer.Stop();
            _uiDebounceTimer.Start();
            return;
        }

        byte[] snapshot = ConfigFileStore.SerializeToUtf8Bytes(settings);
        var assetRefs = settings.EnableAutoBackup ? BackupArchiveService.CaptureMemoAssetRefs(settings) : [];
        bool backupEnabled = settings.EnableAutoBackup;
        lock (_saveLock)
        {
            if (_disposed) return;
            _pendingUtf8Bytes = snapshot;
            _pendingBackupAssetRefs = assetRefs;
            _pendingBackupEnabled = backupEnabled;
            _debounceTimer ??= new System.Threading.Timer(_ => FlushPendingBytes(), null, Timeout.Infinite, Timeout.Infinite);
            _debounceTimer.Change(300, Timeout.Infinite);
        }
    }

    private void OnUiDebounceTick(object? sender, EventArgs e)
    {
        _uiDebounceTimer?.Stop();
        if (_disposed)
        {
            _uiPendingSettings = null;
            return;
        }

        var pending = _uiPendingSettings;
        _uiPendingSettings = null;
        if (pending == null) return;

        byte[] snapshot = ConfigFileStore.SerializeToUtf8Bytes(pending);
        var assetRefs = pending.EnableAutoBackup ? BackupArchiveService.CaptureMemoAssetRefs(pending) : [];
        bool backupEnabled = pending.EnableAutoBackup;
        lock (_saveLock)
        {
            if (_disposed) return;
            _pendingUtf8Bytes = snapshot;
            _pendingBackupAssetRefs = assetRefs;
            _pendingBackupEnabled = backupEnabled;
        }
        _ = Task.Run(FlushPendingBytes);
    }

    public void SaveNow(AppSettings settings)
    {
        StopUiDebounceTimer();

        byte[] utf8 = ConfigFileStore.SerializeToUtf8Bytes(settings);
        lock (_saveLock)
        {
            _pendingUtf8Bytes = null;
            _pendingBackupAssetRefs = null;
            _pendingBackupEnabled = false;
            _debounceTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            _store.WriteAtomicUtf8(utf8);
        }
    }

    private void StopUiDebounceTimer()
    {
        var timer = _uiDebounceTimer;
        if (timer == null) return;

        if (timer.Dispatcher.CheckAccess())
        {
            timer.Stop();
            _uiPendingSettings = null;
        }
        else if (!timer.Dispatcher.HasShutdownStarted)
        {
            _ = timer.Dispatcher.BeginInvoke(() =>
            {
                timer.Stop();
                _uiPendingSettings = null;
            });
        }
    }

    public void ExportTo(string destinationPath, AppSettings settings) =>
        BackupArchiveService.ExportArchive(destinationPath, settings, _store.ConfigDirectory);

    public AppSettings? ImportFrom(string sourcePath)
    {
        var imported = BackupArchiveService.ImportArchiveOrJson(sourcePath, _store.ConfigDirectory);
        if (imported != null)
        {
            MemoAttachmentService.ClearThumbnailCache();
        }
        return imported;
    }

    public List<BackupArchiveEntryInfo> ListAutoBackups() =>
        BackupArchiveService.ListAutoBackups(AutoBackupDirectory);

    public static AppSettings CreateDefaultSettings() =>
        ConfigFileStore.CreateDefaultSettings();

    private void FlushPendingBytes()
    {
        byte[]? bytes;
        IReadOnlyList<BackupMemoAssetRef>? assetRefs;
        bool backupEnabled;
        lock (_saveLock)
        {
            bytes = _pendingUtf8Bytes;
            _pendingUtf8Bytes = null;
            assetRefs = _pendingBackupAssetRefs;
            _pendingBackupAssetRefs = null;
            backupEnabled = _pendingBackupEnabled;
            _pendingBackupEnabled = false;
            if (bytes == null) return;

            try
            {
                _store.WriteAtomicUtf8(bytes);
            }
            catch
            {
                // 静默忽略后台写入偶发 IO 冲突
                return;
            }
        }

        if (!_disposed && backupEnabled)
        {
            var today = DateOnly.FromDateTime(DateTime.Now);
            if (_lastAutoBackupDate != today)
            {
                if (BackupArchiveService.TryEnsureDailyAutoBackupFromSnapshot(
                        bytes,
                        assetRefs ?? [],
                        enableAutoBackup: true,
                        _store.ConfigDirectory,
                        backupDirOverride: null,
                        nowOverride: null,
                        out _))
                {
                    _lastAutoBackupDate = today;
                }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        var uiTimer = _uiDebounceTimer;
        if (uiTimer != null && uiTimer.Dispatcher.CheckAccess())
        {
            uiTimer.Stop();
            var pendingUi = _uiPendingSettings;
            _uiPendingSettings = null;
            if (pendingUi != null)
            {
                SaveNow(pendingUi);
            }
        }
        else
        {
            StopUiDebounceTimer();
        }
        FlushPendingBytes();
        _debounceTimer?.Dispose();
    }
}
