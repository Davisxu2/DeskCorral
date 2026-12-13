namespace DeskCorral.Models;

/// <summary>
/// Google 日历同步的非敏感配置（写入 config.json）。
/// OAuth 客户端凭据与刷新令牌不在这里：它们经 DPAPI 加密单独存放在 google-calendar.dat，
/// 导出配置或便携备份时不会带出。
/// </summary>
public sealed class GoogleCalendarSettings
{
    /// <summary>
    /// 日程围栏要显示的日历 ID；null 表示跟随 Google 日历网页里勾选显示的日历。
    /// </summary>
    public List<string>? CalendarIds { get; set; }

    /// <summary>
    /// 新建日程默认写入的日历 ID；null 表示主日历（primary）。
    /// </summary>
    public string? DefaultCalendarId { get; set; }

    /// <summary>
    /// 后台自动同步间隔（分钟，5 / 15 / 30）。只有桌面上存在日程围栏时才会联网。
    /// </summary>
    public int RefreshMinutes { get; set; } = 5;

    public void Normalize()
    {
        if (RefreshMinutes is not (5 or 15 or 30))
            RefreshMinutes = 5;
        CalendarIds?.RemoveAll(string.IsNullOrWhiteSpace);
        if (string.IsNullOrWhiteSpace(DefaultCalendarId))
            DefaultCalendarId = null;
    }
}
