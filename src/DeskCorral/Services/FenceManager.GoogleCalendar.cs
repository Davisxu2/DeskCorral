using System.Windows;
using System.Windows.Threading;
using DeskCorral.Models;
using DeskCorral.Views;

namespace DeskCorral.Services;

/// <summary>
/// Google 日历 / 日程围栏调度分部：
/// 服务按需懒加载；只有桌面上存在日程围栏且已连接时才按间隔后台同步，删掉最后一个日程围栏即停表。
/// </summary>
public sealed partial class FenceManager
{
    private GoogleCalendarService? _googleCalendar;
    private DispatcherTimer? _calendarSyncTimer;

    /// <summary>Google 日历状态变化（连接/断开/同步完成），设置窗口订阅以刷新界面。</summary>
    public event Action? GoogleCalendarChanged;

    public GoogleCalendarService GoogleCalendar
    {
        get
        {
            if (_googleCalendar == null)
            {
                _googleCalendar = new GoogleCalendarService(_storage.ConfigDirectory);
                _googleCalendar.Changed += OnGoogleCalendarServiceChanged;
            }
            return _googleCalendar;
        }
    }

    private bool HasAgendaFence => Settings.Fences.Any(f => f.Kind == FenceKind.Agenda);

    public FenceData CreateAgendaFence(string? title = null, Rect? bounds = null)
    {
        var pos = GetNextCascadePosition();
        var fence = new FenceData
        {
            Title = string.IsNullOrWhiteSpace(title) ? "日程" : title.Trim(),
            Kind = FenceKind.Agenda,
            AgendaDaysAhead = 7,
            Left = pos.X,
            Top = pos.Y,
            Width = 320,
            Height = 360,
            TintColor = !string.IsNullOrWhiteSpace(Settings.DefaultTintColor) ? Settings.DefaultTintColor : "#14171E",
            HeaderColor = !string.IsNullOrWhiteSpace(Settings.DefaultHeaderColor) ? Settings.DefaultHeaderColor : "#1C2230",
            BackgroundOpacity = Settings.DefaultBackgroundOpacity ?? FencePalette.DefaultOpacity
        };

        ApplyRequestedBounds(fence, bounds);
        Settings.Fences.Add(fence);
        CreateAndShowWindow(fence);
        SaveLayout();
        FencesCollectionChanged?.Invoke();
        return fence;
    }

    /// <summary>启动完成、围栏增删或同步设置变化后调用：按需启停后台同步计时器。</summary>
    public void SyncGoogleCalendarSchedule()
    {
        if (_disposed) return;

        if (!HasAgendaFence)
        {
            _calendarSyncTimer?.Stop();
            _calendarSyncTimer = null;
            return;
        }

        var service = GoogleCalendar;
        if (!service.IsConnected)
        {
            _calendarSyncTimer?.Stop();
            return;
        }

        var interval = TimeSpan.FromMinutes(Settings.GoogleCalendar.RefreshMinutes);
        if (_calendarSyncTimer == null)
        {
            _calendarSyncTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = interval };
            _calendarSyncTimer.Tick += (_, _) => RequestGoogleCalendarSync();
        }
        else if (_calendarSyncTimer.Interval != interval)
        {
            _calendarSyncTimer.Interval = interval;
        }
        if (!_calendarSyncTimer.IsEnabled)
            _calendarSyncTimer.Start();

        if (service.LastSyncLocal == null && !service.IsSyncing)
            RequestGoogleCalendarSync();
    }

    public void RequestGoogleCalendarSync()
    {
        if (_disposed) return;
        var service = GoogleCalendar;
        if (!service.IsConnected) return;
        _ = service.SyncAsync(Settings.GoogleCalendar.CalendarIds);
    }

    public Task<bool> ConnectGoogleCalendarAsync() =>
        GoogleCalendar.ConnectAsync(Settings.GoogleCalendar.CalendarIds);

    public Task DisconnectGoogleCalendarAsync() => GoogleCalendar.DisconnectAsync();

    public void ApplyGoogleCalendarSettingsChanged(bool resync)
    {
        Settings.GoogleCalendar ??= new GoogleCalendarSettings();
        Settings.GoogleCalendar.Normalize();
        SaveLayout();
        SyncGoogleCalendarSchedule();
        if (resync)
            RequestGoogleCalendarSync();
    }

    /// <summary>用户在日程围栏底部输入并回车：写入默认日历。</summary>
    public Task<AgendaEvent> CreateGoogleCalendarEventAsync(AgendaQuickAddResult draft) =>
        GoogleCalendar.CreateEventAsync(Settings.GoogleCalendar.DefaultCalendarId, draft);

    public void OpenGoogleCalendarSettings() => OpenSettingsWindow(SettingsSection.Calendar);

    private void OnGoogleCalendarServiceChanged()
    {
        foreach (var window in _windows.Values)
        {
            if (window.Data.Kind == FenceKind.Agenda)
                window.RefreshAgenda();
        }
        GoogleCalendarChanged?.Invoke();

        // 连接或断开后同步计时器状态（Changed 已在 UI 线程触发）
        if (_googleCalendar != null &&
            (_calendarSyncTimer?.IsEnabled ?? false) != (_googleCalendar.IsConnected && HasAgendaFence))
        {
            SyncGoogleCalendarSchedule();
        }
    }

    private void DisposeGoogleCalendar()
    {
        _calendarSyncTimer?.Stop();
        _calendarSyncTimer = null;
        if (_googleCalendar != null)
        {
            _googleCalendar.Changed -= OnGoogleCalendarServiceChanged;
            _googleCalendar.Dispose();
            _googleCalendar = null;
        }
    }
}
