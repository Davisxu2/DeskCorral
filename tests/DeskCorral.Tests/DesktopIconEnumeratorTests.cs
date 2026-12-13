using DeskCorral.Native;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class DesktopIconEnumeratorTests
{
    [Fact]
    public void NormalizePhysicalRect_HandlesReverseDragDirections()
    {
        var rect = DesktopIconEnumerator.NormalizePhysicalRect(new PointPx(500, 400), new PointPx(120, 90));
        Assert.Equal(120, rect.Left);
        Assert.Equal(90, rect.Top);
        Assert.Equal(500, rect.Right);
        Assert.Equal(400, rect.Bottom);
    }

    [Fact]
    public void IntersectsIconSlot_HandlesNegativeMultiMonitorClientCoordsAndSlotPadding()
    {
        // 假设槽位左上角位于 (100, 100)，格子宽高 90x110
        var slot = new Win32Interop.POINT { X = 100, Y = 100 };

        // 真正框到槽位核心区域 -> 命中
        var hit = new Win32Interop.RECT { Left = 120, Top = 120, Right = 160, Bottom = 160 };
        Assert.True(DesktopIconEnumerator.IntersectsIconSlot(hit, slot, 90, 110));

        // 选框仅仅擦过右侧或底部空白留白（padX = 9, padBottom = 17）-> 不误命中
        var edgeSkimBottom = new Win32Interop.RECT { Left = 110, Top = 195, Right = 170, Bottom = 220 };
        Assert.False(DesktopIconEnumerator.IntersectsIconSlot(edgeSkimBottom, slot, 90, 110));

        var edgeSkimLeft = new Win32Interop.RECT { Left = 80, Top = 120, Right = 108, Bottom = 160 };
        Assert.False(DesktopIconEnumerator.IntersectsIconSlot(edgeSkimLeft, slot, 90, 110));
    }
}
