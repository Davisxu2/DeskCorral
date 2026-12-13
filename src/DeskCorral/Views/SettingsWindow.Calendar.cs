using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using DeskCorral.Models;
using DeskCorral.Services;

namespace DeskCorral.Views;

/// <summary>
/// 设置中心 “Google 日历” 分页：OAuth 客户端、连接/断开、同步间隔、显示日历与默认写入日历。
/// 只有切到本页时才会创建 GoogleCalendarService（懒加载）。
/// </summary>
public partial class SettingsWindow
{
    private const string GoogleCloudConsoleUrl = "https://console.cloud.google.com/apis/credentials";

    private bool _calendarUiLoaded;
    private bool _calendarUiUpdating;

    private sealed record CalendarChoice(string? Id, string Label)
    {
        // AppleComboBoxStyle 的选中框不走 DisplayMemberPath，直接显示 ToString()
        public override string ToString() => Label;
    }

    private void LoadCalendarUi()
    {
        if (!_calendarUiLoaded)
        {
            _calendarUiLoaded = true;
            Closing += (_, _) => CommitCalendarClientFields();
            var service = _manager.GoogleCalendar;
            CalendarClientIdBox.Text = service.ClientId;
            // 密钥不回显明文：已保存时用占位圆点表示，用户不改动则保持原值
            CalendarClientSecretBox.Password = service.HasClientSecret ? SecretPlaceholder : string.Empty;
            if (service.IsConnected && service.Calendars.Count == 0 && !service.IsSyncing)
                _manager.RequestGoogleCalendarSync();
        }
        RefreshCalendarUi();
    }

    private const string SecretPlaceholder = "••••••••";

    private void OnGoogleCalendarChangedExternally()
    {
        if (_calendarUiLoaded && IsLoaded)
            RefreshCalendarUi();
    }

    private void OnFencesChangedForCalendarPage()
    {
        if (_calendarUiLoaded && IsLoaded)
            RefreshCalendarUi();
    }

    private void RefreshCalendarUi()
    {
        var service = _manager.GoogleCalendar;
        var settings = _manager.Settings.GoogleCalendar;
        _calendarUiUpdating = true;
        try
        {
            switch (service.State)
            {
                case GoogleCalendarState.NotConfigured:
                    CalendarStatusTitleText.Text = "尚未连接";
                    CalendarStatusDetailText.Text = service.LastError ?? "先填写下方的 OAuth 客户端 ID 与密钥";
                    CalendarConnectButton.Content = "连接…";
                    break;
                case GoogleCalendarState.Disconnected:
                    CalendarStatusTitleText.Text = "尚未连接";
                    CalendarStatusDetailText.Text = service.LastError ?? "点击“连接”后会在浏览器中打开 Google 授权页面";
                    CalendarConnectButton.Content = "连接…";
                    break;
                case GoogleCalendarState.Connecting:
                    CalendarStatusTitleText.Text = "正在等待浏览器授权…";
                    CalendarStatusDetailText.Text = "请在打开的浏览器页面中登录并允许访问（5 分钟内有效）";
                    CalendarConnectButton.Content = "取消";
                    break;
                case GoogleCalendarState.NeedsReconnect:
                    CalendarStatusTitleText.Text = "授权已失效";
                    CalendarStatusDetailText.Text = service.LastError ?? "请重新连接";
                    CalendarConnectButton.Content = "重新连接…";
                    break;
                default:
                    CalendarStatusTitleText.Text = string.IsNullOrEmpty(service.AccountEmail)
                        ? "已连接 Google 日历"
                        : $"已连接 {service.AccountEmail}";
                    CalendarStatusDetailText.Text = service.IsSyncing
                        ? "同步中…"
                        : service.LastError ?? AgendaLayout.FormatSyncStatus(service.LastSyncLocal, DateTime.Now);
                    CalendarConnectButton.Content = "重新授权…";
                    break;
            }

            bool connected = service.IsConnected;
            CalendarDisconnectButton.Visibility = connected || service.State == GoogleCalendarState.NeedsReconnect
                ? Visibility.Visible
                : Visibility.Collapsed;
            CalendarSyncCard.IsEnabled = connected;

            int agendaCount = _manager.Settings.Fences.Count(f => f.Kind == FenceKind.Agenda);
            CalendarFenceCountText.Text = agendaCount == 0
                ? "桌面上还没有日程围栏"
                : $"桌面上有 {agendaCount} 个日程围栏";

            foreach (ComboBoxItem item in CalendarRefreshCombo.Items)
            {
                if (item.Tag is string tag && tag == settings.RefreshMinutes.ToString())
                {
                    CalendarRefreshCombo.SelectedItem = item;
                    break;
                }
            }

            // 默认写入日历：主日历 + 可写的其它日历
            var choices = new List<CalendarChoice> { new(null, "主日历") };
            choices.AddRange(service.Calendars
                .Where(c => c.CanWrite && !c.IsPrimary)
                .Select(c => new CalendarChoice(c.Id, c.Name)));
            CalendarDefaultCombo.ItemsSource = choices;
            CalendarDefaultCombo.SelectedItem = choices.FirstOrDefault(c => c.Id == settings.DefaultCalendarId) ?? choices[0];

            bool follow = settings.CalendarIds == null;
            CalendarFollowGoogleCheck.IsChecked = follow;
            RebuildCalendarList(service, settings, follow);
        }
        finally
        {
            _calendarUiUpdating = false;
        }
    }

    private void RebuildCalendarList(GoogleCalendarService service, GoogleCalendarSettings settings, bool follow)
    {
        CalendarListPanel.Children.Clear();
        if (service.Calendars.Count == 0)
        {
            CalendarListPanel.Visibility = Visibility.Collapsed;
            return;
        }

        CalendarListPanel.Visibility = Visibility.Visible;
        var visibleIds = new HashSet<string>(
            GoogleCalendarService.SelectCalendars(service.Calendars, settings.CalendarIds).Select(c => c.Id),
            StringComparer.Ordinal);

        foreach (var cal in service.Calendars)
        {
            var row = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var dot = new System.Windows.Shapes.Ellipse
            {
                Width = 9,
                Height = 9,
                Margin = new Thickness(0, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Fill = FencePalette.FreezeBrush(cal.ColorHex)
            };
            var label = new TextBlock
            {
                Text = cal.IsPrimary ? $"{cal.Name}（主日历）" : cal.Name,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 12, 0),
                Foreground = (System.Windows.Media.Brush)FindResource("AppleTextPrimary"),
                FontSize = (double)FindResource("FontSubheadline")
            };
            var check = new CheckBox
            {
                Tag = cal.Id,
                IsChecked = visibleIds.Contains(cal.Id),
                IsEnabled = !follow,
                Style = (Style)FindResource("AppleToggleSwitchStyle"),
                VerticalAlignment = VerticalAlignment.Center
            };
            System.Windows.Automation.AutomationProperties.SetName(check, $"显示日历 {cal.Name}");
            check.Click += OnCalendarVisibilityClick;

            Grid.SetColumn(label, 1);
            Grid.SetColumn(check, 2);
            row.Children.Add(dot);
            row.Children.Add(label);
            row.Children.Add(check);
            CalendarListPanel.Children.Add(row);
        }
    }

    private void CommitCalendarClientFields()
    {
        if (!_calendarUiLoaded) return;
        var service = _manager.GoogleCalendar;
        string id = CalendarClientIdBox.Text.Trim();
        string secret;
        if (CalendarClientSecretBox.Password == SecretPlaceholder)
        {
            // 密钥框未改动：ID 也没变就什么都不做；换了 ID 则旧密钥随旧客户端作废
            if (id == service.ClientId) return;
            secret = string.Empty;
            CalendarClientSecretBox.Password = string.Empty;
        }
        else
        {
            secret = CalendarClientSecretBox.Password.Trim();
        }

        service.SetClientCredentials(id, secret);
        if (secret.Length > 0)
            CalendarClientSecretBox.Password = SecretPlaceholder;
    }

    private void OnCalendarClientFieldLostFocus(object sender, RoutedEventArgs e)
    {
        if (_calendarUiUpdating) return;
        CommitCalendarClientFields();
    }

    private async void OnCalendarConnectClick(object sender, RoutedEventArgs e)
    {
        CommitCalendarClientFields();
        var service = _manager.GoogleCalendar;
        if (service.State == GoogleCalendarState.Connecting)
        {
            service.CancelConnect();
            return;
        }
        if (service.State == GoogleCalendarState.NotConfigured)
        {
            CalendarClientIdBox.Focus();
            RefreshCalendarUi();
            return;
        }

        bool ok = await _manager.ConnectGoogleCalendarAsync();
        if (ok)
        {
            _manager.SyncGoogleCalendarSchedule();
            Activate();
        }
    }

    private async void OnCalendarDisconnectClick(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDialog.Confirm(
                "断开后会撤销 DeskCorral 对你 Google 日历的访问授权，并删除本机保存的令牌。\n日程围栏会保留，重新连接后恢复显示。",
                "断开 Google 日历",
                this,
                confirmText: "断开"))
        {
            return;
        }
        await _manager.DisconnectGoogleCalendarAsync();
        _manager.SyncGoogleCalendarSchedule();
    }

    private void OnCreateAgendaFenceClick(object sender, RoutedEventArgs e) => _manager.CreateAgendaFence();

    private void OnOpenGoogleCloudConsoleClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(GoogleCloudConsoleUrl) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
        }
    }

    private void OnCalendarRefreshChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_calendarUiUpdating || !_calendarUiLoaded) return;
        if (CalendarRefreshCombo.SelectedItem is ComboBoxItem { Tag: string tag } && int.TryParse(tag, out int minutes))
        {
            _manager.Settings.GoogleCalendar.RefreshMinutes = minutes;
            _manager.ApplyGoogleCalendarSettingsChanged(resync: false);
        }
    }

    private void OnCalendarDefaultChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_calendarUiUpdating || !_calendarUiLoaded) return;
        if (CalendarDefaultCombo.SelectedItem is CalendarChoice choice)
        {
            _manager.Settings.GoogleCalendar.DefaultCalendarId = choice.Id;
            _manager.ApplyGoogleCalendarSettingsChanged(resync: false);
        }
    }

    private void OnCalendarFollowGoogleClick(object sender, RoutedEventArgs e)
    {
        if (_calendarUiUpdating) return;
        var settings = _manager.Settings.GoogleCalendar;
        if (CalendarFollowGoogleCheck.IsChecked == true)
        {
            settings.CalendarIds = null;
        }
        else
        {
            // 从“跟随”切到自选：以当前显示的日历为起点
            settings.CalendarIds = GoogleCalendarService
                .SelectCalendars(_manager.GoogleCalendar.Calendars, null)
                .Select(c => c.Id)
                .ToList();
        }
        _manager.ApplyGoogleCalendarSettingsChanged(resync: true);
        RefreshCalendarUi();
    }

    private void OnCalendarVisibilityClick(object sender, RoutedEventArgs e)
    {
        if (_calendarUiUpdating) return;
        var ids = CalendarListPanel.Children
            .OfType<Grid>()
            .SelectMany(g => g.Children.OfType<CheckBox>())
            .Where(c => c.IsChecked == true && c.Tag is string)
            .Select(c => (string)c.Tag)
            .ToList();
        _manager.Settings.GoogleCalendar.CalendarIds = ids;
        _manager.ApplyGoogleCalendarSettingsChanged(resync: true);
    }
}
