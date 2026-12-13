using System.Windows.Media;
using DeskCorral.Native;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class FencePaletteTests
{
    [Fact]
    public void Presets_ContainBothLightAndDarkPalettes_WithUniqueIdsAndValidHex()
    {
        Assert.True(FencePalette.Presets.Count >= 12);
        Assert.True(FencePalette.Presets.Count(p => p.IsLight) >= 6);
        Assert.True(FencePalette.Presets.Count(p => !p.IsLight) >= 6);

        var ids = FencePalette.Presets.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(FencePalette.Presets.Count, ids.Count);

        foreach (var preset in FencePalette.Presets)
        {
            var tint = FencePalette.ParseHexColor(preset.TintHex, Colors.Transparent);
            var header = FencePalette.ParseHexColor(preset.HeaderHex, Colors.Transparent);
            Assert.NotEqual(Colors.Transparent, tint);
            Assert.NotEqual(Colors.Transparent, header);
            Assert.Equal(preset.IsLight, FencePalette.IsLightColor(tint));
        }
    }

    [Theory]
    [InlineData(Win32Interop.FenceVisualBackdrop.Acrylic, false)]
    [InlineData(Win32Interop.FenceVisualBackdrop.Acrylic, true)]
    [InlineData(Win32Interop.FenceVisualBackdrop.GaussianBlur, false)]
    [InlineData(Win32Interop.FenceVisualBackdrop.Solid, false)]
    [InlineData(Win32Interop.FenceVisualBackdrop.Solid, true)]
    public void ComputeSurfaceAlphas_FullIsOpaque_AndHeaderNeverLighter(
        Win32Interop.FenceVisualBackdrop backdrop, bool isLight)
    {
        // 100% 必须完全不透出壁纸（旧映射深色毛玻璃最高只有 ~37%）
        foreach (var preset in FencePalette.OpacityPresets)
        {
            var (body, header) = FencePalette.ComputeSurfaceAlphas(backdrop, preset.Value, isLight, isHovered: false);
            Assert.True(header >= body, $"Header alpha ({header}) should not be lighter than body ({body}).");
        }

        var (fullBody, fullHeader) = FencePalette.ComputeSurfaceAlphas(backdrop, 1.0, isLight, isHovered: false);
        Assert.Equal((byte)255, fullBody);
        Assert.Equal((byte)255, fullHeader);
    }

    [Theory]
    [InlineData(Win32Interop.FenceVisualBackdrop.Acrylic, true, FencePalette.LightGlassFloorAlpha)]
    [InlineData(Win32Interop.FenceVisualBackdrop.Acrylic, false, FencePalette.DarkGlassFloorAlpha)]
    [InlineData(Win32Interop.FenceVisualBackdrop.GaussianBlur, true, FencePalette.LightGlassFloorAlpha)]
    public void ComputeSurfaceAlphas_GlassKeepsFrostFloor_AtLowestSetting(
        Win32Interop.FenceVisualBackdrop backdrop, bool isLight, byte floor)
    {
        // 最通透档仍保留磨砂雾面，否则只剩“模糊的壁纸”，看不出玻璃
        var (lowest, _) = FencePalette.ComputeSurfaceAlphas(backdrop, FencePalette.MinOpacity, isLight, isHovered: false);
        Assert.Equal(floor, lowest);

        var (twenty, _) = FencePalette.ComputeSurfaceAlphas(backdrop, 0.20, isLight, isHovered: false);
        Assert.InRange(twenty, floor, floor + 20);
    }

    [Fact]
    public void ComputeSurfaceAlphas_Solid_PercentMatchesRealOpacity()
    {
        foreach (var preset in FencePalette.OpacityPresets)
        {
            var (body, _) = FencePalette.ComputeSurfaceAlphas(
                Win32Interop.FenceVisualBackdrop.Solid, preset.Value, isLight: false, isHovered: false);
            int expected = (int)Math.Round(preset.Value * 255);
            Assert.InRange(body, expected - 1, expected + 1);
        }
    }

    [Fact]
    public void ComputeSurfaceAlphas_LightGlass_KeepsDarkTextReadable()
    {
        var lightTint = Color.FromRgb(0xF5, 0xF7, 0xFA);
        var (body, _) = FencePalette.ComputeSurfaceAlphas(
            Win32Interop.FenceVisualBackdrop.Acrylic, opacity: 0.20, isLight: true, isHovered: false);
        Assert.True(FencePalette.ShouldUseDarkForeground(lightTint, body));
    }

    [Fact]
    public void ComputeSurfaceAlphas_IsMonotonic_AndClampsOutOfRange()
    {
        byte previous = 0;
        for (double o = 0.0; o <= 1.2; o += 0.05)
        {
            var (body, _) = FencePalette.ComputeSurfaceAlphas(
                Win32Interop.FenceVisualBackdrop.Acrylic, o, isLight: false, isHovered: false);
            Assert.True(body >= previous, $"Alpha must not decrease as opacity rises (at {o:0.00}).");
            previous = body;
        }

        Assert.Equal(FencePalette.MaxOpacity, FencePalette.ClampOpacity(1.5));
        Assert.Equal(FencePalette.MinOpacity, FencePalette.ClampOpacity(-1));
        Assert.Equal(FencePalette.DefaultOpacity, FencePalette.ClampOpacity(double.NaN));
    }

    [Fact]
    public void ShouldUseDarkForeground_GuardsAgainstLowAlphaLightOnDarkWallpaper()
    {
        var lightTint = Color.FromRgb(0xF5, 0xF7, 0xFA);
        var darkTint = Color.FromRgb(0x15, 0x1A, 0x24);

        Assert.False(FencePalette.ShouldUseDarkForeground(lightTint, effectiveBodyAlpha: 51));
        Assert.True(FencePalette.ShouldUseDarkForeground(lightTint, effectiveBodyAlpha: 92));
        Assert.False(FencePalette.ShouldUseDarkForeground(darkTint, effectiveBodyAlpha: 200));
    }

    [Fact]
    public void ComputeSurfaceAlphas_AcrylicAndGaussianBlurMatch_PreventingDragBrightnessJump()
    {
        var acrylic = FencePalette.ComputeSurfaceAlphas(
            Win32Interop.FenceVisualBackdrop.Acrylic, opacity: 0.50, isLight: true, isHovered: true);
        var blur = FencePalette.ComputeSurfaceAlphas(
            Win32Interop.FenceVisualBackdrop.GaussianBlur, opacity: 0.50, isLight: true, isHovered: true);

        Assert.Equal(acrylic, blur);
    }

    [Fact]
    public void MakeDwmAcrylicBaseAbgr_AlwaysHasNonZeroAlpha_AndPacksAbgrOrder()
    {
        var color = Color.FromRgb(0xDC, 0xEB, 0xFF);
        uint lightAbgr = FencePalette.MakeDwmAcrylicBaseAbgr(color, isLight: true);
        uint darkAbgr = FencePalette.MakeDwmAcrylicBaseAbgr(color, isLight: false);

        Assert.True((lightAbgr >> 24) >= 1);
        Assert.True((darkAbgr >> 24) >= 1);
        Assert.Equal(0xDCu, lightAbgr & 0xFFu);
        Assert.Equal(0xEBu, (lightAbgr >> 8) & 0xFFu);
        Assert.Equal(0xFFu, (lightAbgr >> 16) & 0xFFu);
    }

    [Fact]
    public void FindByTintHex_MatchesCaseInsensitively()
    {
        var found = FencePalette.FindByTintHex("#dcebff");
        Assert.NotNull(found);
        Assert.Equal("ice-blue", found!.Id);
        Assert.True(found.IsLight);
    }
}
