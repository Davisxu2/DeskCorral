using System.Globalization;
using System.Text.RegularExpressions;

namespace DeskCorral.Services;

/// <summary>快速新建日程的解析结果（本机时区）。</summary>
public sealed record AgendaQuickAddResult(string Title, DateTime Start, DateTime End, bool IsAllDay);

/// <summary>
/// 日程围栏底部输入框的中文/英文自然语言解析（纯本地、可单测）：
/// “明天下午3点 开会”“周五 9:30-11:00 评审”“12月24日 平安夜”“下周一 10am standup 2小时”。
/// <list type="bullet">
/// <item>有时间无日期：今天（若时刻已过则顺延到明天）</item>
/// <item>有日期无时间：全天日程</item>
/// <item>没写上午/下午时，1–6 点按下午理解（“3点开会”= 15:00）</item>
/// <item>默认时长 1 小时，可写“2小时”“90分钟”“半小时”或“3点-5点”区间</item>
/// </list>
/// </summary>
public static partial class AgendaQuickAddParser
{
    private const string Period = "上午|早上|早晨|清晨|凌晨|中午|下午|傍晚|晚上|夜里|夜间";
    private const string Clock = @"\d{1,2}(?:[:：]\d{2}|点(?:半|\d{1,2}分?)?)?(?:\s*(?:am|pm|a\.m\.|p\.m\.))?";

    [GeneratedRegex(@"(?<!\d)(?<y>\d{4})[-/.年](?<m>\d{1,2})[-/.月](?<d>\d{1,2})[日号]?")]
    private static partial Regex IsoDateRegex();

    [GeneratedRegex(@"(?<!\d)(?<m>\d{1,2})月(?<d>\d{1,2})[日号]?")]
    private static partial Regex ChineseDateRegex();

    [GeneratedRegex(@"(?<![\d:/])(?<m>\d{1,2})/(?<d>\d{1,2})(?![\d/])")]
    private static partial Regex SlashDateRegex();

    [GeneratedRegex(@"大后天|后天|明天|明日|明早|明晚|今天|今日|今晚|tomorrow|tonight|today|tmr", RegexOptions.IgnoreCase)]
    private static partial Regex RelativeDayRegex();

    [GeneratedRegex(@"(?<prefix>下下|下个|下|这个|这|本)?(?:周|星期|礼拜)(?<w>[一二三四五六日天1-7])")]
    private static partial Regex WeekdayRegex();

    [GeneratedRegex(@"(?<p1>" + Period + @")?\s*(?<!\d)(?<t1>" + Clock + @")(?:\s*(?:-|–|—|~|～|到|至)\s*(?<p2>" + Period + @")?\s*(?<t2>" + Clock + @"))?", RegexOptions.IgnoreCase)]
    private static partial Regex TimeRegex();

    [GeneratedRegex(@"^(?<h>\d{1,2})(?:[:：](?<mi>\d{2})|点(?:(?<half>半)|(?<mi2>\d{1,2})分?)?)?\s*(?<ap>am|pm|a\.m\.|p\.m\.)?$", RegexOptions.IgnoreCase)]
    private static partial Regex ClockPartsRegex();

    [GeneratedRegex(@"(?<n>\d+(?:\.\d+)?|[一二两三四五六])\s*个?\s*(?<half>半)?\s*(?:小时|hours?|hrs?|h)(?![a-z])", RegexOptions.IgnoreCase)]
    private static partial Regex HoursRegex();

    [GeneratedRegex(@"(?<n>\d+)\s*(?:分钟|minutes?|mins?)(?![a-z])", RegexOptions.IgnoreCase)]
    private static partial Regex MinutesRegex();

    [GeneratedRegex(@"半个?小时")]
    private static partial Regex HalfHourRegex();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex MultiSpaceRegex();

    public static AgendaQuickAddResult? Parse(string? input, DateTime now)
    {
        string text = (input ?? string.Empty).Trim();
        if (text.Length == 0)
            return null;

        DateTime today = now.Date;
        DateTime? date = null;
        bool impliedEvening = false;
        bool impliedMorning = false;

        // ---- 日期 ----
        if (TryTake(ref text, IsoDateRegex(), out var iso) &&
            TryMakeDate(int.Parse(iso.Groups["y"].Value, CultureInfo.InvariantCulture),
                        int.Parse(iso.Groups["m"].Value, CultureInfo.InvariantCulture),
                        int.Parse(iso.Groups["d"].Value, CultureInfo.InvariantCulture), out var isoDate))
        {
            date = isoDate;
        }
        else if (TryTake(ref text, ChineseDateRegex(), out var cn) ||
                 TryTake(ref text, SlashDateRegex(), out cn))
        {
            int m = int.Parse(cn.Groups["m"].Value, CultureInfo.InvariantCulture);
            int d = int.Parse(cn.Groups["d"].Value, CultureInfo.InvariantCulture);
            if (TryMakeDate(today.Year, m, d, out var md))
            {
                // 没写年份且日期已过 → 理解为明年
                date = md < today && TryMakeDate(today.Year + 1, m, d, out var next) ? next : md;
            }
        }

        if (TryTake(ref text, RelativeDayRegex(), out var rel))
        {
            string word = rel.Value.ToLowerInvariant();
            int offset = word switch
            {
                "大后天" => 3,
                "后天" => 2,
                "明天" or "明日" or "明早" or "明晚" or "tomorrow" or "tmr" => 1,
                _ => 0
            };
            date ??= today.AddDays(offset);
            impliedEvening = word is "今晚" or "明晚" or "tonight";
            impliedMorning = word == "明早";
        }

        if (date == null && TryTake(ref text, WeekdayRegex(), out var wk))
        {
            int target = ParseWeekday(wk.Groups["w"].Value);
            int current = now.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)now.DayOfWeek;
            DateTime thisWeek = today.AddDays(target - current);
            date = wk.Groups["prefix"].Value switch
            {
                "下下" => thisWeek.AddDays(14),
                "下" or "下个" => thisWeek.AddDays(7),
                "这" or "这个" or "本" => thisWeek,
                _ => thisWeek < today ? thisWeek.AddDays(7) : thisWeek
            };
        }

        // ---- 时长（先于时刻摘除，避免“2小时”被当成 2 点） ----
        TimeSpan? duration = null;
        if (TryTake(ref text, HoursRegex(), out var hrs))
        {
            double n = ParseNumber(hrs.Groups["n"].Value);
            if (hrs.Groups["half"].Success) n += 0.5;
            if (n > 0 && n <= 24) duration = TimeSpan.FromHours(n);
        }
        else if (TryTake(ref text, HalfHourRegex(), out _))
        {
            duration = TimeSpan.FromMinutes(30);
        }
        else if (TryTake(ref text, MinutesRegex(), out var mins))
        {
            int n = int.Parse(mins.Groups["n"].Value, CultureInfo.InvariantCulture);
            if (n > 0 && n <= 24 * 60) duration = TimeSpan.FromMinutes(n);
        }

        // ---- 时刻 ----
        TimeSpan? startTime = null;
        TimeSpan? endTime = null;
        foreach (Match tm in TimeRegex().Matches(text))
        {
            string t1 = tm.Groups["t1"].Value;
            string t2 = tm.Groups["t2"].Success ? tm.Groups["t2"].Value : string.Empty;
            bool t1Marked = HasClockMarker(t1);
            bool t2Marked = t2.Length > 0 && HasClockMarker(t2);
            bool hasPeriod = tm.Groups["p1"].Success;
            // 纯数字（如“买3个苹果”）不算时间：需要冒号/点/am/pm，或前面带上午下午，或是“3-5点”区间
            if (!t1Marked && !t2Marked && !hasPeriod)
                continue;

            string? p1 = tm.Groups["p1"].Success ? tm.Groups["p1"].Value : null;
            string? ap2 = t2.Length > 0 ? ReadAmPm(t2) : null;
            string? ap1 = ReadAmPm(t1) ?? ap2;
            if (!TryParseClock(t1, p1, ap1, impliedEvening, impliedMorning, out var s))
                continue;

            if (t2.Length > 0)
            {
                string? p2 = tm.Groups["p2"].Success ? tm.Groups["p2"].Value : p1;
                if (TryParseClock(t2, p2, ap2 ?? ap1, impliedEvening, impliedMorning, out var e))
                {
                    // “11点-1点”这类跨正午区间：结束时刻补 12 小时
                    if (e <= s && e.Add(TimeSpan.FromHours(12)) > s && e.TotalHours < 12)
                        e = e.Add(TimeSpan.FromHours(12));
                    endTime = e;
                }
            }

            startTime = s;
            text = text.Remove(tm.Index, tm.Length).Insert(tm.Index, " ");
            break;
        }

        // ---- 组装 ----
        string title = CleanTitle(text);
        if (title.Length == 0)
            title = "新日程";

        if (startTime is not { } st)
        {
            DateTime day = date ?? today;
            return new AgendaQuickAddResult(title, day, day.AddDays(1), IsAllDay: true);
        }

        DateTime startDay = date ?? today;
        DateTime start = startDay.Add(st);
        if (date == null && start <= now)
            start = start.AddDays(1);

        DateTime end;
        if (endTime is { } et)
        {
            end = start.Date.Add(et);
            if (end <= start) end = end.AddDays(1);
        }
        else
        {
            end = start.Add(duration ?? TimeSpan.FromHours(1));
        }

        return new AgendaQuickAddResult(title, start, end, IsAllDay: false);
    }

    /// <summary>输入框下方的实时预览：“明天 · 12月11日 周五 15:00 – 16:00”。</summary>
    public static string FormatPreview(AgendaQuickAddResult draft, DateTime now)
    {
        string day = AgendaLayout.FormatDayLabel(draft.Start.Date, now.Date);
        if (draft.IsAllDay)
            return $"{day} · 全天";
        string end = draft.End.Date == draft.Start.Date
            ? draft.End.ToString("HH:mm", CultureInfo.InvariantCulture)
            : draft.End.ToString("M月d日 HH:mm", CultureInfo.InvariantCulture);
        return $"{day} {draft.Start.ToString("HH:mm", CultureInfo.InvariantCulture)} – {end}";
    }

    private static bool TryTake(ref string text, Regex regex, out Match match)
    {
        match = regex.Match(text);
        if (!match.Success)
            return false;
        text = text.Remove(match.Index, match.Length).Insert(match.Index, " ");
        return true;
    }

    private static bool HasClockMarker(string token) =>
        token.Contains(':') || token.Contains('：') || token.Contains('点') ||
        ReadAmPm(token) != null;

    private static string? ReadAmPm(string token)
    {
        string t = token.ToLowerInvariant();
        if (t.EndsWith("pm") || t.EndsWith("p.m.")) return "pm";
        if (t.EndsWith("am") || t.EndsWith("a.m.")) return "am";
        return null;
    }

    private static bool TryParseClock(string token, string? period, string? ampm, bool impliedEvening, bool impliedMorning, out TimeSpan time)
    {
        time = default;
        var m = ClockPartsRegex().Match(token.Trim());
        if (!m.Success)
            return false;

        int h = int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture);
        int minute = 0;
        if (m.Groups["mi"].Success) minute = int.Parse(m.Groups["mi"].Value, CultureInfo.InvariantCulture);
        else if (m.Groups["mi2"].Success) minute = int.Parse(m.Groups["mi2"].Value, CultureInfo.InvariantCulture);
        else if (m.Groups["half"].Success) minute = 30;
        if (h > 24 || minute > 59)
            return false;

        if (ampm == "pm")
        {
            if (h < 12) h += 12;
        }
        else if (ampm == "am")
        {
            if (h == 12) h = 0;
        }
        else if (period is "下午" or "傍晚" or "晚上" or "夜里" or "夜间")
        {
            if (h < 12) h += 12;
        }
        else if (period == "中午")
        {
            if (h < 11) h += 12;
        }
        else if (period is "上午" or "早上" or "早晨" or "清晨" or "凌晨")
        {
            if (h == 12) h = 0;
        }
        else if (impliedEvening)
        {
            if (h < 12) h += 12;
        }
        else if (!impliedMorning && h is >= 1 and <= 6)
        {
            h += 12;
        }

        if (h == 24) h = 0;
        time = new TimeSpan(h, minute, 0);
        return true;
    }

    private static int ParseWeekday(string w) => w switch
    {
        "一" or "1" => 1,
        "二" or "2" => 2,
        "三" or "3" => 3,
        "四" or "4" => 4,
        "五" or "5" => 5,
        "六" or "6" => 6,
        _ => 7
    };

    private static double ParseNumber(string n) => n switch
    {
        "一" => 1,
        "二" or "两" => 2,
        "三" => 3,
        "四" => 4,
        "五" => 5,
        "六" => 6,
        _ => double.TryParse(n, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0
    };

    private static bool TryMakeDate(int y, int m, int d, out DateTime date)
    {
        date = default;
        if (y < 1900 || y > 2200 || m < 1 || m > 12 || d < 1 || d > DateTime.DaysInMonth(y, m))
            return false;
        date = new DateTime(y, m, d);
        return true;
    }

    private static string CleanTitle(string text)
    {
        string t = MultiSpaceRegex().Replace(text, " ").Trim();
        t = t.Trim(' ', '，', ',', '。', '.', '、', ':', '：', '-', '–', '~', '～');
        return t.Trim();
    }
}
