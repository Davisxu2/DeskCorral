using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using DeskCorral.Models;
using DeskCorral.Services;
using DeskCorral.Views.Controls;

namespace DeskCorral.Views;

/// <summary>
/// 日程围栏（Google 日历）分部：渲染、快速新建与右键菜单。
/// 数据来自 FenceManager.GoogleCalendar 的内存缓存；每分钟只做本地重排（更新“进行中”、跨日），不联网。
/// </summary>
public partial class FenceWindow
{
    private const string GoogleCalendarWebUrl = "https://calendar.google.com/";

    private DispatcherTimer? _agendaTickTimer;
    private bool _agendaCreateInFlight;
    private string? _lastAgendaSignature;

    private FenceAgendaView CreateAgendaView()
    {
        var view = new FenceAgendaView();
        view.EventActivated += OnAgendaEventActivated;
        view.EventContextMenuRequested += OnAgendaEventContextMenuRequested;
        view.EmptyActionClicked += OnAgendaEmptyActionClicked;
        view.QuickAddTextChanged += OnAgendaQuickAddTextChanged;
        view.QuickAddSubmitted += OnAgendaQuickAddSubmitted;
        view.InputFocusChanged += OnAgendaInputFocusChanged;
        return view;
    }

    private void InitializeAgendaView()
    {
        RefreshAgenda();
        _agendaTickTimer?.Stop();
        _agendaTickTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMinutes(1)
        };
        _agendaTickTimer.Tick += (_, _) => RefreshAgenda();
        _agendaTickTimer.Start();
    }

    private void StopAgendaTimer()
    {
        _agendaTickTimer?.Stop();
        _agendaTickTimer = null;
    }

    /// <summary>服务状态或缓存变化、每分钟心跳、修改显示范围时调用。</summary>
    public void RefreshAgenda()
    {
        if (_agendaView == null || Data.Kind != FenceKind.Agenda || _resourcesCleanedUp)
            return;

        var service = _manager.GoogleCalendar;
        DateTime now = DateTime.Now;
        string? signature = null;

        switch (service.State)
        {
            case GoogleCalendarState.NotConfigured:
                _agendaView.SetQuickAddVisible(false);
                _agendaView.ShowEmptyState(
                    "连接 Google 日历",
                    "填好 OAuth 客户端并授权后，这里显示接下来的日程",
                    "打开设置…");
                break;

            case GoogleCalendarState.Disconnected:
                _agendaView.SetQuickAddVisible(false);
                _agendaView.ShowEmptyState(
                    "尚未连接 Google 日历",
                    service.LastError ?? "授权后这里会显示接下来的日程",
                    "连接 Google 日历…");
                break;

            case GoogleCalendarState.Connecting:
                _agendaView.SetQuickAddVisible(false);
                _agendaView.ShowEmptyState("正在等待浏览器授权…", "请在打开的浏览器页面中登录并允许访问", "取消");
                break;

            case GoogleCalendarState.NeedsReconnect:
                _agendaView.SetQuickAddVisible(false);
                _agendaView.ShowEmptyState("Google 日历授权已失效", service.LastError ?? string.Empty, "重新连接…");
                break;

            default:
                _agendaView.SetQuickAddVisible(true);
                if (service.LastSyncLocal == null)
                {
                    bool failed = !service.IsSyncing && service.LastError != null;
                    bool needsApiEnable = failed && service.LastErrorActionUrl != null;
                    _agendaView.ShowEmptyState(
                        needsApiEnable ? "还差一步：启用 Calendar API" : failed ? "同步失败" : "正在同步…",
                        failed ? service.LastError! : string.Empty,
                        !failed ? null
                            : needsApiEnable && !_agendaEnablePageOpened ? "去启用 Calendar API…"
                            : needsApiEnable ? "已启用，重试"
                            : "重试");
                    break;
                }

                var days = AgendaLayout.Build(service.Events, now, Data.AgendaDaysAhead);
                if (days.Count == 0)
                {
                    string range = Data.AgendaDaysAhead == 1 ? "今天" : $"接下来 {Data.AgendaDaysAhead} 天";
                    _agendaView.ShowEmptyState($"{range}没有日程", "在下方输入框里可以直接新建", null);
                    break;
                }

                signature = BuildAgendaSignature(days);
                if (signature != _lastAgendaSignature)
                    _agendaView.ShowDays(days);
                break;
        }

        _lastAgendaSignature = signature;
        UpdateAgendaHeaderMeta();
    }

    private static string BuildAgendaSignature(IReadOnlyList<AgendaDay> days)
    {
        var sb = new StringBuilder();
        foreach (var day in days)
        {
            sb.Append(day.Label).Append('|');
            foreach (var entry in day.Entries)
            {
                var e = entry.Event;
                sb.Append(e.CalendarId).Append('/').Append(e.Id).Append('/')
                  .Append(e.Title).Append('/').Append(entry.TimeLabel).Append('/')
                  .Append(e.Location).Append('/').Append(e.ColorHex).Append('/')
                  .Append(entry.IsHappeningNow ? '1' : '0').Append(e.IsTentative ? '1' : '0').Append(';');
            }
        }
        return sb.ToString();
    }

    private void UpdateAgendaHeaderMeta()
    {
        if (Data.Kind != FenceKind.Agenda || HeaderMetaText == null)
            return;

        var service = _manager.GoogleCalendar;
        if (service.State != GoogleCalendarState.Connected)
        {
            HeaderMetaText.Visibility = Visibility.Collapsed;
            HeaderMetaText.ToolTip = null;
            return;
        }

        string text = service.IsSyncing
            ? "同步中…"
            : service.LastError != null && service.LastSyncLocal != null
                ? "同步失败"
                : AgendaLayout.FormatSyncStatus(service.LastSyncLocal, DateTime.Now);
        HeaderMetaText.Text = text;
        HeaderMetaText.Visibility = Visibility.Visible;

        string tip = string.IsNullOrEmpty(service.AccountEmail) ? "Google 日历" : $"Google 日历：{service.AccountEmail}";
        if (service.LastError != null)
            tip += $"\n{service.LastError}";
        HeaderMetaText.ToolTip = tip;
    }

    private void OnAgendaEmptyActionClicked()
    {
        var service = _manager.GoogleCalendar;
        switch (service.State)
        {
            case GoogleCalendarState.NotConfigured:
                _manager.OpenGoogleCalendarSettings();
                break;
            case GoogleCalendarState.Disconnected:
            case GoogleCalendarState.NeedsReconnect:
                _ = _manager.ConnectGoogleCalendarAsync();
                break;
            case GoogleCalendarState.Connecting:
                service.CancelConnect();
                break;
            default:
                if (service.LastErrorActionUrl is { } actionUrl && !_agendaEnablePageOpened)
                {
                    // 先带用户去 Cloud 控制台启用 API，按钮随后变成“已启用，重试”
                    _agendaEnablePageOpened = true;
                    OpenAgendaLink(actionUrl);
                    RefreshAgenda();
                    break;
                }
                _agendaEnablePageOpened = false;
                _manager.RequestGoogleCalendarSync();
                break;
        }
    }

    private void OnAgendaQuickAddTextChanged(string text)
    {
        if (_agendaView == null || _agendaCreateInFlight) return;
        var draft = AgendaQuickAddParser.Parse(text, DateTime.Now);
        _agendaView.SetQuickAddPreview(
            draft == null ? null : $"{AgendaQuickAddParser.FormatPreview(draft, DateTime.Now)} · {draft.Title}",
            isError: false);
    }

    private async void OnAgendaQuickAddSubmitted(string text)
    {
        if (_agendaView == null || _agendaCreateInFlight) return;
        var draft = AgendaQuickAddParser.Parse(text, DateTime.Now);
        if (draft == null) return;

        _agendaCreateInFlight = true;
        _agendaView.SetQuickAddBusy(true);
        _agendaView.SetQuickAddPreview("正在写入 Google 日历…", isError: false);
        try
        {
            await _manager.CreateGoogleCalendarEventAsync(draft);
            _agendaView?.ClearQuickAdd();
        }
        catch (GoogleCalendarException ex)
        {
            _agendaView?.SetQuickAddPreview(ex.Message, isError: true);
        }
        finally
        {
            _agendaCreateInFlight = false;
            _agendaView?.SetQuickAddBusy(false);
        }
    }

    private void OnAgendaInputFocusChanged(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_agendaView == null) return;
        _isMemoInputFocused = _agendaView.IsKeyboardFocusWithin;
        ApplyVisualStyle(animate: true);
    }

    private void OnAgendaEventActivated(AgendaEvent ev) => OpenAgendaLink(ev.HtmlLink);

    private void OnAgendaEventContextMenuRequested(AgendaEvent ev)
    {
        var menu = new ContextMenu { PlacementTarget = this, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        menu.Opened += (_, _) =>
        {
            _isContextMenuOpen = true;
            ApplyVisualStyle(animate: true);
        };
        menu.Closed += (_, _) =>
        {
            _isContextMenuOpen = false;
            ApplyVisualStyle(animate: true);
        };

        var openItem = new MenuItem { Header = "在 Google 日历中打开", IsEnabled = IsSafeCalendarLink(ev.HtmlLink) };
        openItem.Click += (_, _) => OpenAgendaLink(ev.HtmlLink);
        menu.Items.Add(openItem);

        var copyItem = new MenuItem { Header = "复制标题与时间" };
        copyItem.Click += (_, _) => CopyAgendaEvent(ev);
        menu.Items.Add(copyItem);

        menu.Items.Add(new Separator());

        var syncItem = new MenuItem { Header = "立即同步" };
        syncItem.Click += (_, _) => _manager.RequestGoogleCalendarSync();
        menu.Items.Add(syncItem);

        menu.IsOpen = true;
    }

    private void AddAgendaMenuItems(ContextMenu menu)
    {
        var service = _manager.GoogleCalendar;

        var syncItem = new MenuItem { Header = "立即同步", IsEnabled = service.IsConnected && !service.IsSyncing };
        syncItem.Click += (_, _) => _manager.RequestGoogleCalendarSync();
        menu.Items.Add(syncItem);

        var rangeMenu = new MenuItem { Header = "显示范围" };
        foreach (int days in AgendaLayout.DaysAheadOptions)
        {
            var item = new MenuItem
            {
                Header = days == 1 ? "仅今天" : $"{days} 天",
                IsCheckable = true,
                IsChecked = Data.AgendaDaysAhead == days
            };
            int captured = days;
            item.Click += (_, _) =>
            {
                Data.AgendaDaysAhead = captured;
                _lastAgendaSignature = null;
                RefreshAgenda();
                _manager.SaveLayout();
            };
            rangeMenu.Items.Add(item);
        }
        menu.Items.Add(rangeMenu);

        var newEventItem = new MenuItem { Header = "新建日程…", IsEnabled = service.IsConnected };
        newEventItem.Click += (_, _) =>
        {
            if (!IsCurrentlyExpanded) ExpandForProgrammaticAction();
            Activate();
            _agendaView?.FocusQuickAdd();
        };
        menu.Items.Add(newEventItem);

        var webItem = new MenuItem { Header = "在浏览器中打开 Google 日历" };
        webItem.Click += (_, _) => OpenAgendaLink(GoogleCalendarWebUrl);
        menu.Items.Add(webItem);

        var settingsItem = new MenuItem { Header = "Google 日历账户与同步设置…" };
        settingsItem.Click += (_, _) => _manager.OpenGoogleCalendarSettings();
        menu.Items.Add(settingsItem);
    }

    private bool _agendaEnablePageOpened;

    private static bool IsSafeCalendarLink(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    private static void OpenAgendaLink(string? url)
    {
        if (!IsSafeCalendarLink(url)) return;
        try
        {
            Process.Start(new ProcessStartInfo(url!) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
        }
    }

    private static void CopyAgendaEvent(AgendaEvent ev)
    {
        string when = ev.IsAllDay
            ? $"{ev.StartLocal:yyyy-MM-dd} 全天"
            : $"{ev.StartLocal:yyyy-MM-dd HH:mm} – {(ev.EndLocal.Date == ev.StartLocal.Date ? ev.EndLocal.ToString("HH:mm") : ev.EndLocal.ToString("yyyy-MM-dd HH:mm"))}";
        string text = string.IsNullOrEmpty(ev.Location) ? $"{ev.Title}\n{when}" : $"{ev.Title}\n{when}\n{ev.Location}";
        try
        {
            Clipboard.SetText(text);
        }
        catch (COMException)
        {
            // 剪贴板被其它进程占用时静默失败
        }
    }
}
