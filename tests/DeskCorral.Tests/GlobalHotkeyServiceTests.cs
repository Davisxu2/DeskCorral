using DeskCorral.Native;

namespace DeskCorral.Tests;

public sealed class GlobalHotkeyServiceTests
{
    [Fact]
    public void TryParseHotkey_ParsesAllBuiltInPeekAndQuickSearchPresets()
    {
        foreach (var (spec, _) in GlobalHotkeyService.PresetHotkeys)
        {
            Assert.True(GlobalHotkeyService.TryParseHotkey(spec, out uint mods, out uint vk), $"Preset Peek hotkey failed: {spec}");
            Assert.NotEqual(0u, mods & GlobalHotkeyService.MOD_NOREPEAT);
            Assert.NotEqual(0u, vk);
        }

        foreach (var (spec, _) in GlobalHotkeyService.PresetQuickSearchHotkeys)
        {
            Assert.True(GlobalHotkeyService.TryParseHotkey(spec, out uint mods, out uint vk), $"Preset QuickSearch hotkey failed: {spec}");
            Assert.NotEqual(0u, mods & GlobalHotkeyService.MOD_NOREPEAT);
            Assert.NotEqual(0u, vk);
        }
    }

    [Theory]
    [InlineData("Win+Shift+F", GlobalHotkeyService.MOD_WIN | GlobalHotkeyService.MOD_SHIFT | GlobalHotkeyService.MOD_NOREPEAT, (uint)'F')]
    [InlineData("control + alt + space", GlobalHotkeyService.MOD_CONTROL | GlobalHotkeyService.MOD_ALT | GlobalHotkeyService.MOD_NOREPEAT, 0x20u)]
    [InlineData("Alt+F12", GlobalHotkeyService.MOD_ALT | GlobalHotkeyService.MOD_NOREPEAT, 0x7Bu)]
    [InlineData("Ctrl+`", GlobalHotkeyService.MOD_CONTROL | GlobalHotkeyService.MOD_NOREPEAT, 0xC0u)]
    public void TryParseHotkey_ResolvesModifiersAndVirtualKeysAccurately(string spec, uint expectedMods, uint expectedVk)
    {
        bool ok = GlobalHotkeyService.TryParseHotkey(spec, out uint mods, out uint vk);

        Assert.True(ok);
        Assert.Equal(expectedMods, mods);
        Assert.Equal(expectedVk, vk);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("F")]
    [InlineData("Ctrl+Alt")]
    [InlineData("Ctrl+A+B")]
    [InlineData("Ctrl+F13")]
    [InlineData("Meta+Space")]
    public void TryParseHotkey_RejectsInvalidSpecs(string? spec)
    {
        Assert.False(GlobalHotkeyService.TryParseHotkey(spec, out _, out _));
    }

    [Fact]
    public void SuggestAlternatives_SkipsCurrentReservedAndUnavailable()
    {
        string[] candidates = ["Win+Shift+F", "Alt+Space", "Ctrl+Alt+Space", "Alt+Q", "Ctrl+Shift+D"];
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Alt+Space" };

        var result = GlobalHotkeyService.SuggestAlternatives(
            candidates,
            current: "win+shift+f",
            reservedByOtherFeature: "Ctrl+Alt+Space",
            isAvailable: spec => !taken.Contains(spec));

        Assert.Equal(["Alt+Q", "Ctrl+Shift+D"], result);
    }

    [Fact]
    public void SuggestAlternatives_ReturnsEmptyWhenNothingAvailable()
    {
        var result = GlobalHotkeyService.SuggestAlternatives(
            ["Alt+Q", "Bogus"], current: null, reservedByOtherFeature: null, isAvailable: _ => false);
        Assert.Empty(result);
    }

    [Fact]
    public void BuildConflictKey_CombinesFeatureAndSpec()
    {
        Assert.Equal("Peek:Win+Shift+F", GlobalHotkeyService.BuildConflictKey("Peek", "Win+Shift+F"));
    }
}
