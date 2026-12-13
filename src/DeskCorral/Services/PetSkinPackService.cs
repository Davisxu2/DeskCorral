using System.IO;
using System.Text.Json;
using System.Windows.Media.Imaging;
using DeskCorral.Models;

namespace DeskCorral.Services;

/// <summary>
/// 分层 PNG 皮肤包可选配置文件（skin.json）。
/// 所有坐标均采用相对图片宽高的 0..1 归一化比例，默认直接适配标准 1448×1086 主体与常见分层手臂贴图。
/// </summary>
public sealed class PetSkinManifest
{
    public string? DisplayName { get; set; }

    /// <summary>主体立绘相对渲染缩放系数（默认 1.0）。</summary>
    public double BodyScale { get; set; } = 1.0;

    /// <summary>主体立绘底部对齐桌面的微调偏移（逻辑像素）。</summary>
    public double BodyOffsetY { get; set; }

    /// <summary>手臂蒙皮宽度微调系数（默认 1.0）。</summary>
    public double ArmWidthScale { get; set; } = 1.0;

    /// <summary>左肩在主体图片上的归一化坐标 (0..1)。</summary>
    public double LeftShoulderU { get; set; } = 0.335;
    public double LeftShoulderV { get; set; } = 0.600;

    /// <summary>右肩在主体图片上的归一化坐标 (0..1)。</summary>
    public double RightShoulderU { get; set; } = 0.684;
    public double RightShoulderV { get; set; } = 0.600;

    /// <summary>左臂 PNG 源图上的 4 个归一化骨骼点 [肩, 肘, 腕, 指尖]。</summary>
    public double[][]? LeftArmBones { get; set; }

    /// <summary>右臂 PNG 源图上的 4 个归一化骨骼点 [肩, 肘, 腕, 指尖]。</summary>
    public double[][]? RightArmBones { get; set; }
}

/// <summary>
/// 皮肤包索引摘要（轻量，供设置面板与右键菜单展示）。
/// </summary>
public readonly record struct PetSkinPackInfo(
    string Id,
    string DisplayName,
    string FolderPath,
    bool HasSmirk,
    bool HasCool,
    bool HasSurprise);

/// <summary>
/// 已解码并冻结的运行时分层皮肤资源（低内存 DecodePixelWidth 约束 + 零文件锁）。
/// </summary>
public sealed class LoadedPetSkinPack
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public required PetSkinManifest Manifest { get; init; }
    public required BitmapSource IdleBody { get; init; }
    public required BitmapSource SmirkBody { get; init; }
    public required BitmapSource CoolBody { get; init; }
    public required BitmapSource SurpriseBody { get; init; }
    public required BitmapSource LeftArm { get; init; }
    public required BitmapSource RightArm { get; init; }

    public required PetPoint2D[] LeftArmBones { get; init; }
    public required PetPoint2D[] RightArmBones { get; init; }
    public required double LeftArmAspect { get; init; }
    public required double RightArmAspect { get; init; }

    public BitmapSource GetBodyForMood(PetSkinMood mood) => mood switch
    {
        PetSkinMood.Smirk => SmirkBody,
        PetSkinMood.Cool => CoolBody,
        PetSkinMood.Surprise => SurpriseBody,
        _ => IdleBody
    };
}

/// <summary>
/// 本地分层 PNG 皮肤包管理与安全加载服务（位于 %AppData%\DeskCorral\pet-skins\）。
/// </summary>
public static class PetSkinPackService
{
    public const string IdleFileName = "idle.png";
    public const string SmirkFileName = "smirk.png";
    public const string CoolFileName = "cool.png";
    public const string SurpriseFileName = "surprise.png";
    public const string LeftArmFileName = "left-arm.png";
    public const string RightArmFileName = "right-arm.png";
    public const string ManifestFileName = "skin.json";

    private const int MaxBodyDecodeWidth = 640;
    private const int MaxArmDecodeWidth = 256;

    // 兼容主流 6 图分层桌宠手臂贴图比例的默认骨骼锚点（0..1）
    private static readonly PetPoint2D[] DefaultLeftArmBones =
    [
        new(0.78, 0.14),
        new(0.55, 0.44),
        new(0.36, 0.67),
        new(0.35, 0.81)
    ];

    private static readonly PetPoint2D[] DefaultRightArmBones =
    [
        new(0.20, 0.14),
        new(0.40, 0.44),
        new(0.50, 0.67),
        new(0.52, 0.81)
    ];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static string SkinsRootDirectory => Path.Combine(
        AppPathResolver.GetDefaultConfigDirectory(),
        "pet-skins");

    /// <summary>
    /// 确保皮肤根目录存在，并生成简明的中文放置指南 README.txt。
    /// </summary>
    public static string EnsureSkinsRootDirectory(string? rootOverride = null)
    {
        string root = string.IsNullOrWhiteSpace(rootOverride) ? SkinsRootDirectory : rootOverride;
        Directory.CreateDirectory(root);

        string readmePath = Path.Combine(root, "README.txt");
        if (!File.Exists(readmePath))
        {
            const string guide = """
                DeskCorral 分层 PNG 桌宠皮肤包目录
                ==================================

                在此目录下新建任意子文件夹（例如 my-pet\），放入以下 PNG 透明底贴图即可自动识别：

                  [必需]
                  - idle.png       常规待机表情主体
                  - left-arm.png   独立左手臂（含肩、肘、手掌）
                  - right-arm.png  独立右手臂（含肩、肘、手掌）

                  [可选（缺失时自动回退至 idle.png）]
                  - smirk.png      连击 ×10 / 开心得意表情
                  - cool.png       连击 ×30 酷炫墨镜表情
                  - surprise.png   高连击断连时的惊讶表情
                  - skin.json      可选锚点/缩放微调配置

                放置后在 DeskCorral「设置 → 桌面小猫」或右键桌宠菜单中选择对应皮肤包即可实时生效。
                """;
            try
            {
                File.WriteAllText(readmePath, guide);
            }
            catch
            {
                // 说明文件写入失败不影响正常加载
            }
        }

        return root;
    }

    /// <summary>
    /// 扫描指定皮肤根目录下的所有有效分层皮肤包（必须包含 idle.png、left-arm.png、right-arm.png）。
    /// </summary>
    public static IReadOnlyList<PetSkinPackInfo> DiscoverSkins(string? rootOverride = null)
    {
        string root = string.IsNullOrWhiteSpace(rootOverride) ? SkinsRootDirectory : rootOverride;
        if (!Directory.Exists(root))
            return [];

        var result = new List<PetSkinPackInfo>();
        try
        {
            foreach (string dir in Directory.GetDirectories(root))
            {
                string id = PetSettings.SanitizeSkinId(Path.GetFileName(dir));
                if (string.IsNullOrEmpty(id))
                    continue;

                if (!IsValidSkinFolder(dir))
                    continue;

                var manifest = TryLoadManifest(dir);
                string displayName = string.IsNullOrWhiteSpace(manifest.DisplayName) ? id : manifest.DisplayName.Trim();
                result.Add(new PetSkinPackInfo(
                    Id: id,
                    DisplayName: displayName,
                    FolderPath: dir,
                    HasSmirk: File.Exists(Path.Combine(dir, SmirkFileName)),
                    HasCool: File.Exists(Path.Combine(dir, CoolFileName)),
                    HasSurprise: File.Exists(Path.Combine(dir, SurpriseFileName))));
            }
        }
        catch
        {
            // 目录枚举异常时返回已发现部分
        }

        result.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase));
        return result;
    }

    public static bool IsValidSkinFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return false;

        return File.Exists(Path.Combine(folderPath, IdleFileName)) &&
               File.Exists(Path.Combine(folderPath, LeftArmFileName)) &&
               File.Exists(Path.Combine(folderPath, RightArmFileName));
    }

    /// <summary>
    /// 安全导入用户本地的皮肤文件夹至 DeskCorral 皮肤目录（无损复制，绝不修改原目录）。
    /// </summary>
    public static (bool Success, string? SkinId, string ErrorMessage) ImportSkinFolder(
        string sourceFolderPath,
        string? rootOverride = null)
    {
        if (string.IsNullOrWhiteSpace(sourceFolderPath) || !Directory.Exists(sourceFolderPath))
            return (false, null, "所选文件夹不存在。");

        if (!IsValidSkinFolder(sourceFolderPath))
            return (false, null, $"文件夹内缺少必需贴图：{IdleFileName}、{LeftArmFileName}、{RightArmFileName}。");

        string rawName = Path.GetFileName(sourceFolderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        string safeId = SanitizeForFolderImport(rawName);
        if (string.IsNullOrEmpty(safeId))
            safeId = "custom-skin";

        string root = EnsureSkinsRootDirectory(rootOverride);
        string targetDir = Path.Combine(root, safeId);

        try
        {
            Directory.CreateDirectory(targetDir);
            string[] filesToCopy =
            [
                IdleFileName, SmirkFileName, CoolFileName, SurpriseFileName,
                LeftArmFileName, RightArmFileName, ManifestFileName
            ];

            string srcFull = Path.GetFullPath(sourceFolderPath);
            string dstFull = Path.GetFullPath(targetDir);
            if (!string.Equals(srcFull, dstFull, StringComparison.OrdinalIgnoreCase))
            {
                foreach (string file in filesToCopy)
                {
                    string srcFile = Path.Combine(sourceFolderPath, file);
                    if (File.Exists(srcFile))
                    {
                        File.Copy(srcFile, Path.Combine(targetDir, file), overwrite: true);
                    }
                }
            }

            return (true, safeId, string.Empty);
        }
        catch (Exception ex)
        {
            return (false, null, $"导入皮肤失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 加载并冻结指定 ID 的分层皮肤包（若指定 ID 不存在则自动回退到首个可用皮肤包）。
    /// </summary>
    public static LoadedPetSkinPack? TryLoadSkin(string? skinId, string? rootOverride = null)
    {
        var skins = DiscoverSkins(rootOverride);
        if (skins.Count == 0)
            return null;

        string cleanId = PetSettings.SanitizeSkinId(skinId);
        PetSkinPackInfo selected = skins[0];
        if (!string.IsNullOrEmpty(cleanId))
        {
            for (int i = 0; i < skins.Count; i++)
            {
                if (string.Equals(skins[i].Id, cleanId, StringComparison.OrdinalIgnoreCase))
                {
                    selected = skins[i];
                    break;
                }
            }
        }

        string dir = selected.FolderPath;
        var idle = TryDecodeFrozenBitmap(Path.Combine(dir, IdleFileName), MaxBodyDecodeWidth);
        var leftArm = TryDecodeFrozenBitmap(Path.Combine(dir, LeftArmFileName), MaxArmDecodeWidth);
        var rightArm = TryDecodeFrozenBitmap(Path.Combine(dir, RightArmFileName), MaxArmDecodeWidth);
        if (idle == null || leftArm == null || rightArm == null)
            return null;

        var smirk = TryDecodeFrozenBitmap(Path.Combine(dir, SmirkFileName), MaxBodyDecodeWidth) ?? idle;
        var cool = TryDecodeFrozenBitmap(Path.Combine(dir, CoolFileName), MaxBodyDecodeWidth) ?? smirk;
        var surprise = TryDecodeFrozenBitmap(Path.Combine(dir, SurpriseFileName), MaxBodyDecodeWidth) ?? idle;

        var manifest = TryLoadManifest(dir);
        var leftBones = ParseBonesOrDefault(manifest.LeftArmBones, DefaultLeftArmBones);
        var rightBones = ParseBonesOrDefault(manifest.RightArmBones, DefaultRightArmBones);

        return new LoadedPetSkinPack
        {
            Id = selected.Id,
            DisplayName = selected.DisplayName,
            Manifest = manifest,
            IdleBody = idle,
            SmirkBody = smirk,
            CoolBody = cool,
            SurpriseBody = surprise,
            LeftArm = leftArm,
            RightArm = rightArm,
            LeftArmBones = leftBones,
            RightArmBones = rightBones,
            LeftArmAspect = leftArm.PixelHeight > 0 ? (double)leftArm.PixelWidth / leftArm.PixelHeight : 0.8,
            RightArmAspect = rightArm.PixelHeight > 0 ? (double)rightArm.PixelWidth / rightArm.PixelHeight : 0.8
        };
    }

    private static PetSkinManifest TryLoadManifest(string dir)
    {
        string path = Path.Combine(dir, ManifestFileName);
        if (!File.Exists(path))
            return new PetSkinManifest();

        try
        {
            string json = File.ReadAllText(path);
            var parsed = JsonSerializer.Deserialize<PetSkinManifest>(json, JsonOptions);
            if (parsed != null)
            {
                parsed.BodyScale = Math.Clamp(double.IsFinite(parsed.BodyScale) ? parsed.BodyScale : 1.0, 0.5, 2.0);
                parsed.ArmWidthScale = Math.Clamp(double.IsFinite(parsed.ArmWidthScale) ? parsed.ArmWidthScale : 1.0, 0.5, 2.0);
                parsed.LeftShoulderU = Math.Clamp(parsed.LeftShoulderU, 0.05, 0.95);
                parsed.LeftShoulderV = Math.Clamp(parsed.LeftShoulderV, 0.05, 0.95);
                parsed.RightShoulderU = Math.Clamp(parsed.RightShoulderU, 0.05, 0.95);
                parsed.RightShoulderV = Math.Clamp(parsed.RightShoulderV, 0.05, 0.95);
                return parsed;
            }
        }
        catch
        {
            // skin.json 格式错误时静默回退默认配置
        }

        return new PetSkinManifest();
    }

    private static PetPoint2D[] ParseBonesOrDefault(double[][]? raw, PetPoint2D[] fallback)
    {
        if (raw == null || raw.Length < 4)
            return fallback;

        var parsed = new PetPoint2D[4];
        for (int i = 0; i < 4; i++)
        {
            if (raw[i] == null || raw[i].Length < 2 || !double.IsFinite(raw[i][0]) || !double.IsFinite(raw[i][1]))
                return fallback;

            parsed[i] = new PetPoint2D(
                Math.Clamp(raw[i][0], 0.0, 1.0),
                Math.Clamp(raw[i][1], 0.0, 1.0));
        }
        return parsed;
    }

    private static BitmapSource? TryDecodeFrozenBitmap(string filePath, int maxDecodeWidth)
    {
        if (!File.Exists(filePath))
            return null;

        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.DecodePixelWidth = maxDecodeWidth;
            bmp.StreamSource = stream;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static string SanitizeForFolderImport(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
            return string.Empty;

        Span<char> buffer = stackalloc char[Math.Min(64, rawName.Length)];
        int len = 0;
        foreach (char ch in rawName.Trim())
        {
            if (len >= buffer.Length) break;
            if (ch is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|')
                continue;
            buffer[len++] = ch;
        }

        string candidate = new string(buffer[..len]).Replace("..", "_", StringComparison.Ordinal).Trim('.', ' ');
        return PetSettings.SanitizeSkinId(candidate);
    }
}
