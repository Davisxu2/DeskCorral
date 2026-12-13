using System.Globalization;

namespace DeskCorral.Services;

public sealed record AgendaEntry(AgendaEvent Event, string TimeLabel, bool IsHappeningNow);

public sealed record AgendaDay(DateTime Date, string Label, IReadOnlyList<AgendaEntry> Entries);

/// <summary>
/// 日程围栏的纯排版逻辑：按天分组、生成“今天 · 12月10日 周四”标题与时间标签。
/// 已结束的日程不再显示；跨天日程在覆盖的每一天都出现。
/// </summary>
public static class AgendaLayout
{
    public static readonly int[] DaysAheadOptions = [1, 3, 7, 14];

    public const int MaxDaysAhead = 14;

    public static int NormalizeDaysAhead(int days) =>
        DaysAheadOptions.Contains(days) ? days : 7;

    public static List<AgendaDay> Build(IEnumerable<AgendaEvent> events, DateTime now, int daysAhead)
    {
        daysAhead = NormalizeDaysAhead(daysAhead);
        DateTime today = now.Date;
        DateTime rangeEnd = today.AddDays(daysAhead);

        var source = events
            .Where(e => e.EndLocal > now && e.StartLocal < rangeEnd)
            .ToList();

        var days = new List<AgendaDay>();
        for (DateTime day = today; day < rangeEnd; day = day.AddDays(1))
        {
            DateTime dayEnd = day.AddDays(1);
            var entries = source
                .Where(e => e.StartLocal < dayEnd && e.EndLocal > day)
                .OrderBy(e => e.IsAllDay ? 0 : 1)
                .ThenBy(e => e.StartLocal)
                .ThenBy(e => e.Title, StringComparer.CurrentCulture)
                .Select(e => new AgendaEntry(
                    e,
                    FormatTimeLabel(e, day),
                    !e.IsAllDay && e.StartLocal <= now && e.EndLocal > now))
                .ToList();

            if (entries.Count > 0)
                days.Add(new AgendaDay(day, FormatDayLabel(day, today), entries));
        }
        return days;
    }

    public static string FormatDayLabel(DateTime day, DateTime today)
    {
        int delta = (day.Date - today.Date).Days;
        string date = day.ToString("M月d日", CultureInfo.InvariantCulture);
        string week = FormatWeekday(day.DayOfWeek);
        return delta switch
        {
            0 => $"今天 · {date} {week}",
            1 => $"明天 · {date} {week}",
            2 => $"后天 · {date} {week}",
            _ => $"{week} · {date}"
        };
    }

    public static string FormatWeekday(DayOfWeek dow) => dow switch
    {
        DayOfWeek.Monday => "周一",
        DayOfWeek.Tuesday => "周二",
        DayOfWeek.Wednesday => "周三",
        DayOfWeek.Thursday => "周四",
        DayOfWeek.Friday => "周五",
        DayOfWeek.Saturday => "周六",
        _ => "周日"
    };

    /// <summary>
    /// 时间标签：全天 / 09:00 – 10:00；跨天日程在中间日显示“全天”，首尾日显示“起 / 止”时刻。
    /// </summary>
    public static string FormatTimeLabel(AgendaEvent e, DateTime day)
    {
        if (e.IsAllDay)
            return "全天";

        DateTime dayEnd = day.Date.AddDays(1);
        bool startsToday = e.StartLocal >= day.Date;
        bool endsToday = e.EndLocal <= dayEnd;

        if (startsToday && endsToday)
            return $"{e.StartLocal:HH:mm} – {e.EndLocal:HH:mm}";
        if (startsToday)
            return $"{e.StartLocal:HH:mm} 起";
        if (endsToday)
            return $"至 {e.EndLocal:HH:mm}";
        return "全天";
    }

    /// <summary>头部副标题用的“已同步 15:20 / 同步中…”文案。</summary>
    public static string FormatSyncStatus(DateTime? lastSync, DateTime now)
    {
        if (lastSync is not { } t) return "尚未同步";
        if ((now - t).TotalMinutes < 1) return "刚刚同步";
        return t.Date == now.Date ? $"已同步 {t:HH:mm}" : $"已同步 {t:M月d日 HH:mm}";
    }
}
