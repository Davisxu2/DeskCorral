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
    private readonly object _writerLock = new();
    private System.Threading.Timer? _debounceTimer;
    private DispatcherTimer? _uiDebounceTimer;
    private AppSettings? _uiPendingSettings;
    private sealed record Snapshot(byte[] Bytes, IReadOnlyList<BackupMemoAssetRef> Assets, bool BackupEnabled);
    private Snapshot? _pending;
    private const int MaxRetries = 3;
    private int _retryCount;
    private int _consecutiveFailures;
    public event Action<Exception>? AutoSaveFailed;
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

        QueueSnapshot(settings, 300);
    }

    private void QueueSnapshot(AppSettings settings, int delayMs)
    {
        var snapshot = new Snapshot(ConfigFileStore.SerializeToUtf8Bytes(settings),
            settings.EnableAutoBackup ? BackupArchiveService.CaptureMemoAssetRefs(settings) : [],
            settings.EnableAutoBackup);
        lock (_saveLock)
        {
            if (_disposed) return;
            _pending = snapshot;
            _retryCount = 0;
            _debounceTimer ??= new System.Threading.Timer(_ => FlushPendingBytes(), null, Timeout.Infinite, Timeout.Infinite);
            _debounceTimer.Change(delayMs, Timeout.Infinite);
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

        QueueSnapshot(pending, 0);
    }

    public void SaveNow(AppSettings settings)
    {
        StopUiDebounceTimer();

        byte[] utf8 = ConfigFileStore.SerializeToUtf8Bytes(settings);
        lock (_writerLock)
        {
            lock (_saveLock)
            {
                _pending = null;
                _debounceTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            }
            _store.WriteAtomicUtf8(utf8);
            _consecutiveFailures = 0;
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

    public void BackUpBeforeSync(AppSettings settings) =>
        BackupArchiveService.ExportArchiveFromSnapshot(
            Path.Combine(ConfigDirectory, "Backups", $"before-sync-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.ofbackup"),
            ConfigFileStore.SerializeToUtf8Bytes(settings), BackupArchiveService.CaptureMemoAssetRefs(settings),
            ConfigDirectory, requireRestorable: true);

    public void SaveRestoredSettings(AppSettings current, AppSettings restored)
    {
        TodoSyncService.ClearLinks(restored);
        try { SaveNow(restored); }
        catch
        {
            ScheduleSave(current);
            throw;
        }
    }

    public AppSettings? ImportFrom(string sourcePath)
    {
        var imported = BackupArchiveService.ImportArchiveOrJson(sourcePath, _store.ConfigDirectory);
        if (imported != null)
        {
            TodoSyncService.ClearLinks(imported);
            MemoAttachmentService.ClearThumbnailCache();
        }
        return imported;
    }

    public List<BackupArchiveEntryInfo> ListAutoBackups() =>
        BackupArchiveService.ListAutoBackups(AutoBackupDirectory);

    public static AppSettings CreateDefaultSettings() =>
        ConfigFileStore.CreateDefaultSettings();

    private void FlushPendingBytes(bool final = false)
    {
        Snapshot? snapshot;
        Exception? failure = null;
        lock (_writerLock)
        {
            lock (_saveLock)
            {
                if (_disposed && !final) return;
                snapshot = _pending;
                if (snapshot == null) return;
            }

            try
            {
                _store.WriteAtomicUtf8(snapshot.Bytes);
                _consecutiveFailures = 0;
                lock (_saveLock)
                {
                    if (ReferenceEquals(_pending, snapshot)) _pending = null;
                }
            }
            catch (Exception ex) when (!final && (ex is IOException or UnauthorizedAccessException))
            {
                System.Diagnostics.Trace.TraceWarning("自动保存失败：{0}", ex.Message);
                lock (_saveLock)
                {
                    if (_disposed) return;
                    // 每份快照独立重试，但连续写盘失败只在成功后清零。
                    if (ReferenceEquals(_pending, snapshot) && _retryCount < MaxRetries)
                        _debounceTimer?.Change(300 << _retryCount++, Timeout.Infinite);
                    if (++_consecutiveFailures != MaxRetries + 1) return;
                    failure = ex;
                }
            }
        }

        if (failure != null)
        {
            AutoSaveFailed?.Invoke(failure);
            return;
        }
        if (!_disposed && snapshot.BackupEnabled)
        {
            var today = DateOnly.FromDateTime(DateTime.Now);
            if (_lastAutoBackupDate != today)
            {
                if (BackupArchiveService.TryEnsureDailyAutoBackupFromSnapshot(
                        snapshot.Bytes,
                        snapshot.Assets,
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
        lock (_saveLock)
        {
            _disposed = true;
            _debounceTimer?.Dispose();
            _debounceTimer = null;
        }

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
        FlushPendingBytes(final: true);
    }
}
