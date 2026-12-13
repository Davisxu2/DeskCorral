using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class ChineseLunarCalendarHelperTests
{
    [Fact]
    public void FormatAll_MatchesScreenshotSampleDate()
    {
        var sample = new DateTime(2026, 11, 27, 0, 44, 9);

        Assert.Equal("00:44:09", ChineseLunarCalendarHelper.FormatTime(sample, use24Hour: true, showSeconds: true));
        Assert.Equal("00:44", ChineseLunarCalendarHelper.FormatTime(sample, use24Hour: true, showSeconds: false));
        Assert.Equal(string.Empty, ChineseLunarCalendarHelper.FormatMeridiem(sample, use24Hour: true));
        Assert.Equal("11月27日 星期五", ChineseLunarCalendarHelper.FormatGregorianDate(sample));
        Assert.Equal("丙午年十月十九", ChineseLunarCalendarHelper.FormatLunarDate(sample));
    }

    [Fact]
    public void FormatTime_12HourModeHandlesMidnightAndAfternoon()
    {
        var midnight = new DateTime(2026, 11, 27, 0, 5, 9);
        var afternoon = new DateTime(2026, 11, 27, 15, 8, 2);

        Assert.Equal("12:05:09", ChineseLunarCalendarHelper.FormatTime(midnight, use24Hour: false, showSeconds: true));
        Assert.Equal("AM", ChineseLunarCalendarHelper.FormatMeridiem(midnight, use24Hour: false));

        Assert.Equal("03:08", ChineseLunarCalendarHelper.FormatTime(afternoon, use24Hour: false, showSeconds: false));
        Assert.Equal("PM", ChineseLunarCalendarHelper.FormatMeridiem(afternoon, use24Hour: false));
    }

    [Fact]
    public void FormatLunarDate_HandlesLeapMonthCorrectly()
    {
        // 2025年农历闰六月初一对应公历 2025-07-25
        var leapDay = new DateTime(2025, 7, 25);
        Assert.Equal("乙巳年闰六月初一", ChineseLunarCalendarHelper.FormatLunarDate(leapDay));
    }
}
