using System.Text.Json;
using DeskCorral.Models;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class PetDogCoatTests
{
    [Fact]
    public void PetPalette_SupportsShibaAndCreamPuppyWithFrozenBrushesAndFeatures()
    {
        var shiba = PetPalette.ForCoat(PetCoat.Shiba);
        Assert.True(shiba.ShowEyebrowBeans);
        Assert.False(shiba.FloppyEars);
        Assert.True(shiba.ShowPuppyTongue);
        Assert.True(shiba.HideWhiskers);
        Assert.True(shiba.FurBrush.IsFrozen);
        Assert.True(shiba.EffectiveEarBrush.IsFrozen);
        Assert.True(shiba.EffectiveNoseBrush.IsFrozen);

        var puppy = PetPalette.ForCoat(PetCoat.CreamPuppy);
        Assert.False(puppy.ShowEyebrowBeans);
        Assert.True(puppy.FloppyEars);
        Assert.True(puppy.ShowPuppyTongue);
        Assert.True(puppy.HideWhiskers);
        Assert.True(puppy.FurBrush.IsFrozen);
        Assert.True(puppy.EffectiveEarBrush.IsFrozen);
        Assert.True(puppy.EffectiveNoseBrush.IsFrozen);

        Assert.Equal("元气柴犬", PetPalette.GetDisplayName(PetCoat.Shiba));
        Assert.Equal("奶油小狗", PetPalette.GetDisplayName(PetCoat.CreamPuppy));
        Assert.True(PetPalette.IsDogCharacter(PetCoat.Shiba));
        Assert.True(PetPalette.IsDogCharacter(PetCoat.CreamPuppy));
        Assert.False(PetPalette.IsDogCharacter(PetCoat.Orange));
    }

    [Fact]
    public void PetSettings_RoundTripsDogCoatsCleanly()
    {
        var settings = new AppSettings
        {
            Pet = new PetSettings { Coat = PetCoat.Shiba }
        };
        byte[] json = ConfigFileStore.SerializeToUtf8Bytes(settings);
        var loaded = ConfigFileStore.TryDeserializeUtf8(json);

        Assert.NotNull(loaded);
        Assert.Equal(PetCoat.Shiba, loaded!.Pet.Coat);

        // 也验证整型枚举与 camelCase JSON 反序列化兼容性
        var loadedIntEnum = ConfigFileStore.TryDeserializeUtf8("{\"pet\":{\"coat\":7}}"u8);
        Assert.NotNull(loadedIntEnum);
        Assert.Equal(PetCoat.CreamPuppy, loadedIntEnum!.Pet.Coat);
    }
}
