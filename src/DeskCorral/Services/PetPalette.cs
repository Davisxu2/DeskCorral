using System.Windows.Media;
using DeskCorral.Models;

namespace DeskCorral.Services;

/// <summary>
/// 桌面萌宠的矢量配色方案（所有画刷预冻结，零运行时分配，支持 4 套经典猫咪与 2 套狗狗）。
/// </summary>
public sealed class PetPalette
{
    public required SolidColorBrush FurBrush { get; init; }
    public required SolidColorBrush FurShadeBrush { get; init; }
    public SolidColorBrush? EarFillBrush { get; init; }
    public required SolidColorBrush MuzzleBrush { get; init; }
    public required SolidColorBrush OutlineBrush { get; init; }
    public required SolidColorBrush InnerEarBrush { get; init; }
    public required SolidColorBrush CheekBrush { get; init; }
    public required SolidColorBrush PawPadBrush { get; init; }
    public required SolidColorBrush EyeOuterBrush { get; init; }
    public required SolidColorBrush EyePupilBrush { get; init; }
    public required SolidColorBrush EyeHighlightBrush { get; init; }
    public SolidColorBrush? NoseBrush { get; init; }
    public required SolidColorBrush NoseMouthBrush { get; init; }
    public required SolidColorBrush StripeBrush { get; init; }
    public required bool ShowStripes { get; init; }
    public required bool ShowMuzzlePatch { get; init; }
    public bool ShowEyebrowBeans { get; init; }
    public bool FloppyEars { get; init; }
    public bool ShowPuppyTongue { get; init; }
    public bool HideWhiskers { get; init; }

    public SolidColorBrush EffectiveEarBrush => EarFillBrush ?? FurBrush;
    public SolidColorBrush EffectiveNoseBrush => NoseBrush ?? DefaultCatNoseBrush;

    public static PetPalette ForCoat(PetCoat coat) => coat switch
    {
        PetCoat.Orange => Orange,
        PetCoat.Black => Black,
        PetCoat.Blue => Blue,
        PetCoat.Shiba => Shiba,
        PetCoat.CreamPuppy => CreamPuppy,
        _ => White
    };

    public static string GetDisplayName(PetCoat coat) => coat switch
    {
        PetCoat.Orange => "温暖橘猫",
        PetCoat.Black => "丝绒黑猫",
        PetCoat.Blue => "英短蓝猫",
        PetCoat.CustomSkin => "分层皮肤包",
        PetCoat.Shiba => "元气柴犬",
        PetCoat.CreamPuppy => "奶油小狗",
        _ => "经典奶白猫"
    };

    public static bool IsLayeredSkin(PetCoat coat) => coat == PetCoat.CustomSkin;

    public static bool IsDogCharacter(PetCoat coat) => coat is PetCoat.Shiba or PetCoat.CreamPuppy;

    private static readonly SolidColorBrush DefaultCatNoseBrush = FencePalette.FreezeBrush("#E598A8");
    private static readonly SolidColorBrush DogNoseDarkBrownBrush = FencePalette.FreezeBrush("#2D1E19");
    private static readonly SolidColorBrush CreamPuppyEarBrush = FencePalette.FreezeBrush("#D9B282");

    private static readonly PetPalette White = new()
    {
        FurBrush = FencePalette.FreezeBrush("#FAF7F2"),
        FurShadeBrush = FencePalette.FreezeBrush("#EDE6DC"),
        MuzzleBrush = FencePalette.FreezeBrush("#FFFFFF"),
        OutlineBrush = FencePalette.FreezeBrush("#2D2A32"),
        InnerEarBrush = FencePalette.FreezeBrush("#F5B8C4"),
        CheekBrush = FencePalette.FreezeBrush("#66FF9BB0"),
        PawPadBrush = FencePalette.FreezeBrush("#F2A8B8"),
        EyeOuterBrush = FencePalette.FreezeBrush("#242228"),
        EyePupilBrush = FencePalette.FreezeBrush("#242228"),
        EyeHighlightBrush = FencePalette.FreezeBrush("#FFFFFF"),
        NoseMouthBrush = FencePalette.FreezeBrush("#2D2A32"),
        StripeBrush = FencePalette.FreezeBrush("#00000000"),
        ShowStripes = false,
        ShowMuzzlePatch = false
    };

    private static readonly PetPalette Orange = new()
    {
        FurBrush = FencePalette.FreezeBrush("#F2AE63"),
        FurShadeBrush = FencePalette.FreezeBrush("#E39649"),
        MuzzleBrush = FencePalette.FreezeBrush("#FFF4E4"),
        OutlineBrush = FencePalette.FreezeBrush("#3A291C"),
        InnerEarBrush = FencePalette.FreezeBrush("#F4B6A8"),
        CheekBrush = FencePalette.FreezeBrush("#66FF8B7B"),
        PawPadBrush = FencePalette.FreezeBrush("#E9968A"),
        EyeOuterBrush = FencePalette.FreezeBrush("#2A1E15"),
        EyePupilBrush = FencePalette.FreezeBrush("#2A1E15"),
        EyeHighlightBrush = FencePalette.FreezeBrush("#FFFFFF"),
        NoseMouthBrush = FencePalette.FreezeBrush("#3A291C"),
        StripeBrush = FencePalette.FreezeBrush("#CC7A2F"),
        ShowStripes = true,
        ShowMuzzlePatch = true
    };

    private static readonly PetPalette Black = new()
    {
        FurBrush = FencePalette.FreezeBrush("#2C2D34"),
        FurShadeBrush = FencePalette.FreezeBrush("#202127"),
        MuzzleBrush = FencePalette.FreezeBrush("#363740"),
        OutlineBrush = FencePalette.FreezeBrush("#141519"),
        InnerEarBrush = FencePalette.FreezeBrush("#7D6370"),
        CheekBrush = FencePalette.FreezeBrush("#48FF8BA7"),
        PawPadBrush = FencePalette.FreezeBrush("#8B717E"),
        EyeOuterBrush = FencePalette.FreezeBrush("#F5C344"),
        EyePupilBrush = FencePalette.FreezeBrush("#1D1B1A"),
        EyeHighlightBrush = FencePalette.FreezeBrush("#FFFDF5"),
        NoseMouthBrush = FencePalette.FreezeBrush("#C6B8BE"),
        StripeBrush = FencePalette.FreezeBrush("#00000000"),
        ShowStripes = false,
        ShowMuzzlePatch = false
    };

    private static readonly PetPalette Blue = new()
    {
        FurBrush = FencePalette.FreezeBrush("#8B95A5"),
        FurShadeBrush = FencePalette.FreezeBrush("#768193"),
        MuzzleBrush = FencePalette.FreezeBrush("#C6CDD8"),
        OutlineBrush = FencePalette.FreezeBrush("#262B35"),
        InnerEarBrush = FencePalette.FreezeBrush("#CFA5B2"),
        CheekBrush = FencePalette.FreezeBrush("#58FFA2B8"),
        PawPadBrush = FencePalette.FreezeBrush("#C597A5"),
        EyeOuterBrush = FencePalette.FreezeBrush("#F2BD4B"),
        EyePupilBrush = FencePalette.FreezeBrush("#1E2026"),
        EyeHighlightBrush = FencePalette.FreezeBrush("#FFFFFF"),
        NoseMouthBrush = FencePalette.FreezeBrush("#262B35"),
        StripeBrush = FencePalette.FreezeBrush("#00000000"),
        ShowStripes = false,
        ShowMuzzlePatch = true
    };

    private static readonly PetPalette Shiba = new()
    {
        FurBrush = FencePalette.FreezeBrush("#E89B48"),
        FurShadeBrush = FencePalette.FreezeBrush("#D68535"),
        EarFillBrush = FencePalette.FreezeBrush("#E08D3B"),
        MuzzleBrush = FencePalette.FreezeBrush("#FFF6E9"),
        OutlineBrush = FencePalette.FreezeBrush("#3A2618"),
        InnerEarBrush = FencePalette.FreezeBrush("#F4C7A1"),
        CheekBrush = FencePalette.FreezeBrush("#58FF8C7A"),
        PawPadBrush = FencePalette.FreezeBrush("#E3988C"),
        EyeOuterBrush = FencePalette.FreezeBrush("#261B14"),
        EyePupilBrush = FencePalette.FreezeBrush("#261B14"),
        EyeHighlightBrush = FencePalette.FreezeBrush("#FFFFFF"),
        NoseBrush = DogNoseDarkBrownBrush,
        NoseMouthBrush = FencePalette.FreezeBrush("#3A2618"),
        StripeBrush = FencePalette.FreezeBrush("#FFF7EC"),
        ShowStripes = false,
        ShowMuzzlePatch = true,
        ShowEyebrowBeans = true,
        FloppyEars = false,
        ShowPuppyTongue = true,
        HideWhiskers = true
    };

    private static readonly PetPalette CreamPuppy = new()
    {
        FurBrush = FencePalette.FreezeBrush("#FAF3E6"),
        FurShadeBrush = FencePalette.FreezeBrush("#ECE0CC"),
        EarFillBrush = CreamPuppyEarBrush,
        MuzzleBrush = FencePalette.FreezeBrush("#FFFDF8"),
        OutlineBrush = FencePalette.FreezeBrush("#3D2B1F"),
        InnerEarBrush = FencePalette.FreezeBrush("#C59969"),
        CheekBrush = FencePalette.FreezeBrush("#62FF99A8"),
        PawPadBrush = FencePalette.FreezeBrush("#EAB0A6"),
        EyeOuterBrush = FencePalette.FreezeBrush("#2D1E17"),
        EyePupilBrush = FencePalette.FreezeBrush("#2D1E17"),
        EyeHighlightBrush = FencePalette.FreezeBrush("#FFFFFF"),
        NoseBrush = DogNoseDarkBrownBrush,
        NoseMouthBrush = FencePalette.FreezeBrush("#3D2B1F"),
        StripeBrush = FencePalette.FreezeBrush("#00000000"),
        ShowStripes = false,
        ShowMuzzlePatch = true,
        ShowEyebrowBeans = false,
        FloppyEars = true,
        ShowPuppyTongue = true,
        HideWhiskers = true
    };
}
