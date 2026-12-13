using DeskCorral.Services;

namespace DeskCorral.Tests;

public class AgendaQuickAddParserTests
{
    // 2026-12-10 是周四
    private static readonly DateTime Now = new(2026, 12, 10, 10, 0, 0);

    private static AgendaQuickAddResult Parse(string text) =>
        AgendaQuickAddParser.Parse(text, Now) ?? throw new Xunit.Sdk.XunitException("解析结果为 null");

    [Fact]
    public void EmptyInput_ReturnsNull()
    {
        Assert.Null(AgendaQuickAddParser.Parse("", Now));
        Assert.Null(AgendaQuickAddParser.Parse("   ", Now));
        Assert.Null(AgendaQuickAddParser.Parse(null, Now));
    }

    [Fact]
    public void TomorrowAfternoon_DefaultsToOneHour()
    {
        var r = Parse("明天下午3点 开会");
        Assert.Equal("开会", r.Title);
        Assert.False(r.IsAllDay);
        Assert.Equal(new DateTime(2026, 12, 11, 15, 0, 0), r.Start);
        Assert.Equal(new DateTime(2026, 12, 11, 16, 0, 0), r.End);
    }

    [Fact]
    public void WeekdayWithColonRange()
    {
        var r = Parse("周五 9:30-11:00 评审");
        Assert.Equal("评审", r.Title);
        Assert.Equal(new DateTime(2026, 12, 11, 9, 30, 0), r.Start);
        Assert.Equal(new DateTime(2026, 12, 11, 11, 0, 0), r.End);
    }

    [Fact]
    public void PastWeekdayWithoutPrefix_MeansNextWeek()
    {
        var r = Parse("周二 复盘");
        Assert.True(r.IsAllDay);
        Assert.Equal(new DateTime(2026, 12, 15), r.Start);
    }

    [Fact]
    public void NextWeekMonday_EnglishAmAndDuration()
    {
        var r = Parse("下周一 10am standup 2小时");
        Assert.Equal("standup", r.Title);
        Assert.Equal(new DateTime(2026, 12, 14, 10, 0, 0), r.Start);
        Assert.Equal(new DateTime(2026, 12, 14, 12, 0, 0), r.End);
    }

    [Fact]
    public void ChineseDateWithoutTime_IsAllDay()
    {
        var r = Parse("12月24日 平安夜");
        Assert.True(r.IsAllDay);
        Assert.Equal("平安夜", r.Title);
        Assert.Equal(new DateTime(2026, 12, 24), r.Start);
        Assert.Equal(new DateTime(2026, 12, 25), r.End);
    }

    [Fact]
    public void PastMonthDay_RollsToNextYear()
    {
        var r = Parse("3月1日 报税");
        Assert.Equal(new DateTime(2027, 3, 1), r.Start);
    }

    [Fact]
    public void IsoDate_IsAllDay()
    {
        var r = Parse("2026-12-31 跨年");
        Assert.True(r.IsAllDay);
        Assert.Equal(new DateTime(2026, 12, 31), r.Start);
        Assert.Equal("跨年", r.Title);
    }

    [Fact]
    public void BareSmallHour_IsAfternoon()
    {
        var r = Parse("3点 牙医");
        Assert.Equal(new DateTime(2026, 12, 10, 15, 0, 0), r.Start);
        Assert.Equal("牙医", r.Title);
    }

    [Fact]
    public void TimeAlreadyPassedToday_MovesToTomorrow()
    {
        var r = Parse("9点 晨会");
        Assert.Equal(new DateTime(2026, 12, 11, 9, 0, 0), r.Start);
    }

    [Fact]
    public void PlainNumbersAreNotTimes()
    {
        var r = Parse("买3个苹果");
        Assert.True(r.IsAllDay);
        Assert.Equal("买3个苹果", r.Title);
        Assert.Equal(Now.Date, r.Start);
    }

    [Fact]
    public void TonightHalfPast()
    {
        var r = Parse("今晚8点半 看电影");
        Assert.Equal(new DateTime(2026, 12, 10, 20, 30, 0), r.Start);
        Assert.Equal("看电影", r.Title);
    }

    [Fact]
    public void AfternoonRangeWithoutFirstMarker()
    {
        var r = Parse("下午3-5点 写报告");
        Assert.Equal(new DateTime(2026, 12, 10, 15, 0, 0), r.Start);
        Assert.Equal(new DateTime(2026, 12, 10, 17, 0, 0), r.End);
        Assert.Equal("写报告", r.Title);
    }

    [Fact]
    public void RangeAcrossNoon()
    {
        var r = Parse("明天 11点-1点 会议");
        Assert.Equal(new DateTime(2026, 12, 11, 11, 0, 0), r.Start);
        Assert.Equal(new DateTime(2026, 12, 11, 13, 0, 0), r.End);
    }

    [Theory]
    [InlineData("明天中午12点 午饭", 12)]
    [InlineData("明天中午1点 午饭", 13)]
    [InlineData("明天上午12点 午夜", 0)]
    [InlineData("明早8点 跑步", 8)]
    public void PeriodWords(string text, int expectedHour)
    {
        var r = Parse(text);
        Assert.Equal(expectedHour, r.Start.Hour);
    }

    [Fact]
    public void OneAndHalfHours_ChineseNumeral()
    {
        var r = Parse("明天10点 健身 一个半小时");
        Assert.Equal(new DateTime(2026, 12, 11, 10, 0, 0), r.Start);
        Assert.Equal(new DateTime(2026, 12, 11, 11, 30, 0), r.End);
        Assert.Equal("健身", r.Title);
    }

    [Fact]
    public void HalfHourAndMinutes()
    {
        Assert.Equal(TimeSpan.FromMinutes(30), Parse("明天10点 电话 半小时").End - Parse("明天10点 电话 半小时").Start);
        Assert.Equal(TimeSpan.FromMinutes(45), Parse("明天10点 电话 45分钟").End - Parse("明天10点 电话 45分钟").Start);
    }

    [Fact]
    public void OnlyTime_UsesDefaultTitle()
    {
        var r = Parse("明天3点");
        Assert.Equal("新日程", r.Title);
    }

    [Fact]
    public void FormatPreview_TimedAndAllDay()
    {
        Assert.Equal("明天 · 12月11日 周五 15:00 – 16:00", AgendaQuickAddParser.FormatPreview(Parse("明天下午3点 开会"), Now));
        Assert.Equal("周四 · 12月24日 · 全天", AgendaQuickAddParser.FormatPreview(Parse("12月24日 平安夜"), Now));
    }
}
