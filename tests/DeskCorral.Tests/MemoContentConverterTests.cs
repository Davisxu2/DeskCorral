using DeskCorral.Models;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class MemoContentConverterTests
{
    [Fact]
    public void TextToChecklist_ParsesCompletedAndPendingPrefixes()
    {
        string input = """
            [x] 买牛奶
            - [X] 回复邮件
            - [ ] 准备周报
            • 整理桌面
            
            预约牙医
            """;

        var items = MemoContentConverter.TextToChecklist(input);

        Assert.Equal(5, items.Count);
        Assert.True(items[0].IsCompleted);
        Assert.Equal("买牛奶", items[0].Text);
        Assert.True(items[1].IsCompleted);
        Assert.Equal("回复邮件", items[1].Text);
        Assert.False(items[2].IsCompleted);
        Assert.Equal("准备周报", items[2].Text);
        Assert.False(items[3].IsCompleted);
        Assert.Equal("整理桌面", items[3].Text);
        Assert.False(items[4].IsCompleted);
        Assert.Equal("预约牙医", items[4].Text);
    }

    [Fact]
    public void ChecklistToTextAndBack_RoundTripsLosslessly()
    {
        var original = new List<MemoChecklistItem>
        {
            new() { Text = "发送月报", IsCompleted = true },
            new() { Text = "联系客户确认尺寸", IsCompleted = false }
        };

        string text = MemoContentConverter.ChecklistToText(original);
        var restored = MemoContentConverter.TextToChecklist(text);

        Assert.Equal(2, restored.Count);
        Assert.True(restored[0].IsCompleted);
        Assert.Equal("发送月报", restored[0].Text);
        Assert.False(restored[1].IsCompleted);
        Assert.Equal("联系客户确认尺寸", restored[1].Text);
    }
}
