using System.Globalization;

namespace DeskCorral.Services;

/// <summary>
/// 零依赖的中国农历干支日期与桌面时钟格式化工具（基于 .NET 内置 ChineseLunisolarCalendar）。
/// </summary>
public static class ChineseLunarCalendarHelper
{
    private static readonly ChineseLunisolarCalendar LunarCalendar = new();

    private static readonly string[] CelestialStems =
    [
        "甲", "乙", "丙", "丁", "戊", "己", "庚", "辛", "壬", "癸"
    ];

    private static readonly string[] TerrestrialBranches =
    [
        "子", "丑", "寅", "卯", "辰", "巳", "午", "未", "申", "酉", "戌", "亥"
    ];

    private static readonly string[] LunarMonths =
    [
        "正月", "二月", "三月", "四月", "五月", "六月",
        "七月", "八月", "九月", "十月", "冬月", "腊月"
    ];

    private static readonly string[] LunarDays =
    [
        "初一", "初二", "初三", "初四", "初五", "初六", "初七", "初八", "初九", "初十",
        "十一", "十二", "十三", "十四", "十五", "十六", "十七", "十八", "十九", "二十",
        "廿一", "廿二", "廿三", "廿四", "廿五", "廿六", "廿七", "廿八", "廿九", "三十"
    ];

    private static readonly string[] ChineseWeekdays =
    [
        "日", "一", "二", "三", "四", "五", "六"
    ];

    public static string FormatTime(DateTime dateTime, bool use24Hour, bool showSeconds)
    {
        int hour = use24Hour
            ? dateTime.Hour
            : (dateTime.Hour % 12 == 0 ? 12 : dateTime.Hour % 12);

        return showSeconds
            ? $"{hour:00}:{dateTime.Minute:00}:{dateTime.Second:00}"
            : $"{hour:00}:{dateTime.Minute:00}";
    }

    public static string FormatMeridiem(DateTime dateTime, bool use24Hour)
    {
        if (use24Hour) return string.Empty;
        return dateTime.Hour < 12 ? "AM" : "PM";
    }

    public static string FormatGregorianDate(DateTime dateTime)
    {
        string weekday = ChineseWeekdays[(int)dateTime.DayOfWeek];
        return $"{dateTime.Month}月{dateTime.Day}日 星期{weekday}";
    }

    /// <summary>
    /// 格式化为传统干支农历日期，例如：“丙午年十月十九”或“乙巳年闰六月初五”。
    /// </summary>
    public static string FormatLunarDate(DateTime dateTime)
    {
        DateTime dateOnly = dateTime.Date;
        if (dateOnly < LunarCalendar.MinSupportedDateTime || dateOnly > LunarCalendar.MaxSupportedDateTime)
        {
            return string.Empty;
        }

        int sexagenary = LunarCalendar.GetSexagenaryYear(dateOnly);
        int stemIdx = LunarCalendar.GetCelestialStem(sexagenary) - 1;
        int branchIdx = LunarCalendar.GetTerrestrialBranch(sexagenary) - 1;

        int lunarYear = LunarCalendar.GetYear(dateOnly);
        int rawMonth = LunarCalendar.GetMonth(dateOnly);
        int leapMonth = LunarCalendar.GetLeapMonth(lunarYear);
        int day = LunarCalendar.GetDayOfMonth(dateOnly);

        bool isLeapMonth = false;
        int actualMonth = rawMonth;
        if (leapMonth > 0)
        {
            if (rawMonth == leapMonth)
            {
                isLeapMonth = true;
                actualMonth = rawMonth - 1;
            }
            else if (rawMonth > leapMonth)
            {
                actualMonth = rawMonth - 1;
            }
        }

        if (stemIdx < 0 || stemIdx >= CelestialStems.Length ||
            branchIdx < 0 || branchIdx >= TerrestrialBranches.Length ||
            actualMonth < 1 || actualMonth > LunarMonths.Length ||
            day < 1 || day > LunarDays.Length)
        {
            return string.Empty;
        }

        string leapPrefix = isLeapMonth ? "闰" : string.Empty;
        return $"{CelestialStems[stemIdx]}{TerrestrialBranches[branchIdx]}年{leapPrefix}{LunarMonths[actualMonth - 1]}{LunarDays[day - 1]}";
    }
}
