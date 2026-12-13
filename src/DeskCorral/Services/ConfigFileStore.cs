using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using DeskCorral.Models;

namespace DeskCorral.Services;

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class AppJsonContext : JsonSerializerContext;

/// <summary>
/// 纯 BCL 无 WPF 依赖的配置文件原子读写器（供 GUI StorageService 与无头 CLI/MCP 离线回退共用）。
/// </summary>
/// <summary>配置文件存在但多次重试后仍无法读取（被占用或无权限），调用方不得用默认配置覆盖它。</summary>
public sealed class ConfigUnreadableException(string path, Exception inner)
    : IOException($"无法读取配置文件：{path}（{inner.Message}）", inner)
{
    public string ConfigPath { get; } = path;
}

public sealed class ConfigFileStore
{
    /// <summary>GUI 与 CLI/MCP 读写 config.json 时共用的跨进程命名互斥体。</summary>
    public const string ConfigFileMutexName = @"Local\DeskCorral_ConfigFile_Lock";

    private static ReadOnlySpan<byte> BackdropModePropertyUtf8 => "\"backdropMode\""u8;
    private static ReadOnlySpan<byte> OnboardingCompletedPropertyUtf8 => "\"onboardingCompleted\""u8;
    private static ReadOnlySpan<byte> Utf8Bom => [0xEF, 0xBB, 0xBF];

    private readonly string _configPath;

    public string ConfigPath => _configPath;
    public string ConfigDirectory => Path.GetDirectoryName(_configPath) ?? string.Empty;

    public ConfigFileStore(string? customConfigPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customConfigPath))
        {
            _configPath = customConfigPath;
        }
        else
        {
            _configPath = AppPathResolver.GetDefaultConfigPath();
        }
    }

    public static AppSettings? TryDeserializeUtf8(ReadOnlySpan<byte> utf8)
    {
        try
        {
            return DeserializeUtf8Core(utf8) ?? TryDeserializeWithUnknownEnumValues(utf8);
        }
        catch
        {
            return TryDeserializeWithUnknownEnumValues(utf8);
        }
    }

    /// <summary>
    /// 修复本版本不认识的枚举值后重新解析：fences[].kind 改写为 Custom 并记入 unrecognizedKind，
    /// pet.coat（含已移除的形象）回退为默认小猫。没有可修复的内容或修复后仍无法解析时返回 null。
    /// </summary>
    internal static AppSettings? TryDeserializeWithUnknownEnumValues(ReadOnlySpan<byte> utf8)
    {
        try
        {
            if (JsonNode.Parse(StripUtf8Bom(utf8).ToArray()) is not JsonObject root)
                return null;
            bool repaired = TryRepairPetCoat(root);
            foreach (var node in FindProperty(root, "fences") as JsonArray ?? [])
            {
                if (node is not JsonObject fence) continue;
                string? kindKey = FindPropertyName(fence, "kind");
                if (kindKey == null || fence[kindKey] is not JsonValue kindValue) continue;
                if (!kindValue.TryGetValue(out string? raw) || string.IsNullOrWhiteSpace(raw)) continue;
                if (IsKnownFenceKindName(raw)) continue;

                fence[kindKey] = nameof(FenceKind.Custom);
                fence[FindPropertyName(fence, "unrecognizedKind") ?? "unrecognizedKind"] = raw;
                repaired = true;
            }
            if (!repaired)
                return null;

            return DeserializeUtf8Core(System.Text.Encoding.UTF8.GetBytes(root.ToJsonString()));
        }
        catch
        {
            return null;
        }
    }

    private static bool TryRepairPetCoat(JsonObject root)
    {
        if (FindProperty(root, "pet") is not JsonObject pet) return false;
        if (FindPropertyName(pet, "coat") is not { } coatKey || pet[coatKey] is not JsonValue coatValue) return false;
        if (!coatValue.TryGetValue(out string? raw)) return false;
        if (Enum.TryParse(raw, ignoreCase: true, out PetCoat coat) && Enum.IsDefined(coat)) return false;

        pet[coatKey] = nameof(PetCoat.White);
        return true;
    }

    private static bool IsKnownFenceKindName(string raw) =>
        Enum.TryParse(raw, ignoreCase: true, out FenceKind kind) && Enum.IsDefined(kind);

    private static string? FindPropertyName(JsonObject obj, string name)
    {
        foreach (var kv in obj)
        {
            if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase))
                return kv.Key;
        }
        return null;
    }

    private static JsonNode? FindProperty(JsonObject obj, string name) =>
        FindPropertyName(obj, name) is { } key ? obj[key] : null;

    private static AppSettings? DeserializeUtf8Core(ReadOnlySpan<byte> utf8)
    {
        ReadOnlySpan<byte> payload = StripUtf8Bom(utf8);
        var loaded = JsonSerializer.Deserialize(payload, AppJsonContext.Default.AppSettings);
        if (loaded == null)
            return null;

        NormalizeSettings(loaded);
        if (!ContainsAsciiCaseInsensitive(payload, BackdropModePropertyUtf8) && !loaded.EnableAcrylicBackdrop)
        {
            loaded.BackdropMode = FenceBackdropMode.SolidTranslucent;
        }
        if (!ContainsAsciiCaseInsensitive(payload, OnboardingCompletedPropertyUtf8))
        {
            loaded.OnboardingCompleted = true;
        }
        return loaded;
    }

    /// <summary>
    /// 读取配置。只有文件内容确实无法解析时才备份并回退默认配置；
    /// 读取被其他进程短暂占用（如原子替换瞬间、杀软扫描）会重试，仍失败则抛出 <see cref="ConfigUnreadableException"/>，
    /// 绝不用默认配置覆盖一个只是暂时读不到的配置文件。
    /// </summary>
    public AppSettings Load()
    {
        using var fileLock = AcquireConfigFileLock();

        if (File.Exists(_configPath))
        {
            byte[] utf8 = ReadAllBytesWithRetry(_configPath);
            AppSettings? loaded = null;
            try
            {
                loaded = DeserializeUtf8Core(utf8);
            }
            catch
            {
                loaded = null;
            }

            if (loaded != null)
            {
                return loaded;
            }

            // 含有本版本不认识的围栏类型或桌宠形象：只降级这几处，不重置整份布局。
            // 原文件先留一份备份，修复后的内容等下次正常保存时再落盘。
            loaded = TryDeserializeWithUnknownEnumValues(utf8);
            if (loaded != null)
            {
                TryBackupCorruptedConfig();
                return loaded;
            }

            // 内容损坏（含 JSON 字面量 null）：先留存原文件再回退默认配置
            TryBackupCorruptedConfig();
        }

        var defaults = CreateDefaultSettings();
        SaveNow(defaults);
        return defaults;
    }

    public void SaveNow(AppSettings settings)
    {
        byte[] utf8 = SerializeToUtf8Bytes(settings);
        WriteAtomicUtf8(utf8);
    }

    private static byte[] ReadAllBytesWithRetry(string path)
    {
        const int maxAttempts = 10;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return File.ReadAllBytes(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= maxAttempts)
                    throw new ConfigUnreadableException(path, ex);
                Thread.Sleep(100);
            }
        }
    }

    /// <summary>
    /// 获取跨进程配置文件锁（GUI 防抖写盘与 CLI/MCP 离线读写共用）。同一线程可重入；
    /// 3 秒内拿不到锁时返回未持有的句柄并照常继续（GUI 是配置的权威来源，不能因此卡死）。
    /// </summary>
    public static ConfigFileLock AcquireConfigFileLock()
    {
        Mutex? mutex = null;
        try
        {
            mutex = new Mutex(initiallyOwned: false, ConfigFileMutexName);
            bool owned;
            try
            {
                owned = mutex.WaitOne(TimeSpan.FromSeconds(3));
            }
            catch (AbandonedMutexException)
            {
                owned = true;
            }
            return new ConfigFileLock(mutex, owned);
        }
        catch
        {
            mutex?.Dispose();
            return new ConfigFileLock(null, false);
        }
    }

    public sealed class ConfigFileLock(Mutex? mutex, bool owned) : IDisposable
    {
        private Mutex? _mutex = mutex;
        private bool _owned = owned;

        public bool IsOwned => _owned;

        public void Dispose()
        {
            if (_mutex == null) return;
            if (_owned)
            {
                try { _mutex.ReleaseMutex(); } catch { /* ignore */ }
                _owned = false;
            }
            _mutex.Dispose();
            _mutex = null;
        }
    }

    public static byte[] SerializeToUtf8Bytes(AppSettings settings) =>
        JsonSerializer.SerializeToUtf8Bytes(settings, AppJsonContext.Default.AppSettings);

    public void ExportTo(string destinationPath, AppSettings settings)
    {
        File.WriteAllBytes(destinationPath, SerializeToUtf8Bytes(settings));
    }

    public AppSettings? ImportFrom(string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath)) return null;
        byte[] utf8;
        try
        {
            utf8 = File.ReadAllBytes(sourcePath);
        }
        catch
        {
            return null;
        }

        try
        {
            var loaded = JsonSerializer.Deserialize(StripUtf8Bom(utf8), AppJsonContext.Default.AppSettings);
            if (loaded == null) return null;
            NormalizeSettings(loaded);
            return loaded;
        }
        catch
        {
            return TryDeserializeWithUnknownEnumValues(utf8);
        }
    }

    public void WriteAtomicUtf8(byte[] utf8)
    {
        string? dir = Path.GetDirectoryName(_configPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        using var fileLock = AcquireConfigFileLock();
        string tempPath = _configPath + ".tmp";
        File.WriteAllBytes(tempPath, utf8);
        File.Move(tempPath, _configPath, overwrite: true);
    }

    public static void NormalizeSettings(AppSettings settings)
    {
        settings.Fences ??= [];
        settings.Rules ??= [];
        settings.LayoutSnapshots ??= [];
        settings.DisplayLayouts ??= [];
        settings.Pet ??= new PetSettings();
        settings.AiOrganizePreferences ??= string.Empty;
        if (settings.AiOrganizePreferences.Length > OrganizePlanService.MaxPreferencesLength)
            settings.AiOrganizePreferences = settings.AiOrganizePreferences[..OrganizePlanService.MaxPreferencesLength];
        settings.Pet.Normalize();
        settings.Translation ??= new TranslationSettings();
        settings.Translation.Normalize();
        settings.GoogleCalendar ??= new GoogleCalendarSettings();
        settings.GoogleCalendar.Normalize();
        if (string.IsNullOrWhiteSpace(settings.PeekHotkey))
            settings.PeekHotkey = "Win+Shift+F";
        if (string.IsNullOrWhiteSpace(settings.QuickSearchHotkey))
            settings.QuickSearchHotkey = "Ctrl+Shift+Space";
        foreach (var snap in settings.LayoutSnapshots)
        {
            snap.Fences ??= [];
        }
        NormalizeFences(settings.Fences);
    }

    private static void NormalizeFences(List<FenceData> fences)
    {
        foreach (var fence in fences)
        {
            fence.Items ??= [];
            FenceItemHelper.NormalizeItems(fence.Items);
            fence.MemoChecklist ??= [];
            fence.MemoChecklist.RemoveAll(i => i == null);
            foreach (var todo in fence.MemoChecklist)
            {
                if (string.IsNullOrWhiteSpace(todo.Id))
                    todo.Id = Guid.NewGuid().ToString("N");
                todo.Text ??= string.Empty;
                if (!Enum.IsDefined(todo.Priority))
                    todo.Priority = MemoPriority.None;
                if (!string.IsNullOrWhiteSpace(todo.DueDate) &&
                    !DateOnly.TryParseExact(todo.DueDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                {
                    todo.DueDate = null;
                }
                if (!string.IsNullOrWhiteSpace(todo.ReminderAt))
                {
                    if (DateTime.TryParseExact(
                            todo.ReminderAt.Trim(),
                            ["yyyy-MM-ddTHH:mm", "yyyy-MM-dd HH:mm"],
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.None,
                            out var parsedReminder))
                    {
                        todo.ReminderAt = parsedReminder.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);
                    }
                    else
                    {
                        todo.ReminderAt = null;
                        todo.ReminderNotified = false;
                    }
                }
                else
                {
                    todo.ReminderAt = null;
                    todo.ReminderNotified = false;
                }
            }
            fence.MemoAttachments ??= [];
            fence.MemoAttachments.RemoveAll(a => a == null || !MemoAttachment.IsValidFileName(a.FileName));
            foreach (var att in fence.MemoAttachments)
            {
                if (string.IsNullOrWhiteSpace(att.Id))
                    att.Id = Guid.NewGuid().ToString("N");
                att.FileName = att.FileName.Trim();
            }
            fence.MemoText ??= string.Empty;
            if (fence.MemoFontSize < 10 || fence.MemoFontSize > 28)
                fence.MemoFontSize = 13.5;
            if (!Enum.IsDefined(fence.DockEdge))
                fence.DockEdge = FenceDockEdge.None;
            if (fence.Kind == FenceKind.Clock)
            {
                fence.IsRolledUp = false;
                fence.RollUpUpward = false;
                fence.DockEdge = FenceDockEdge.None;
            }
            if (!Enum.IsDefined(fence.SortMode))
                fence.SortMode = FenceSortMode.Manual;
            if (!Enum.IsDefined(fence.Kind))
            {
                // 数字形式的未知类型同样保留原值
                fence.UnrecognizedKind ??= ((int)fence.Kind).ToString(CultureInfo.InvariantCulture);
                fence.Kind = FenceKind.Custom;
            }
            else if (!string.IsNullOrWhiteSpace(fence.UnrecognizedKind))
            {
                // 曾被旧版本降级的围栏：当前版本认识原类型就还原
                if (fence.Kind == FenceKind.Custom && IsKnownFenceKindName(fence.UnrecognizedKind))
                {
                    Enum.TryParse(fence.UnrecognizedKind, ignoreCase: true, out FenceKind restored);
                    fence.Kind = restored;
                    fence.UnrecognizedKind = null;
                }
            }
            fence.AgendaDaysAhead = AgendaLayout.NormalizeDaysAhead(fence.AgendaDaysAhead);
        }
    }

    public static AppSettings CreateDefaultSettings()
    {
        var appsFence = new FenceData
        {
            Title = "常用程序",
            Kind = FenceKind.Custom,
            Left = 64,
            Top = 64,
            Width = 368,
            Height = 256,
            TintColor = "#151A24",
            HeaderColor = "#1F293B"
        };

        var docsFence = new FenceData
        {
            Title = "文档与资料",
            Kind = FenceKind.Custom,
            Left = 64,
            Top = 344,
            Width = 368,
            Height = 256,
            TintColor = "#161C22",
            HeaderColor = "#1E2E2B"
        };

        string desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var desktopPortal = new FenceData
        {
            Title = "桌面传送门",
            Kind = FenceKind.FolderPortal,
            PortalPath = desktopDir,
            Left = 456,
            Top = 64,
            Width = 416,
            Height = 536,
            TintColor = "#141821",
            HeaderColor = "#242238"
        };

        var todayMemo = new FenceData
        {
            Title = "今日待办",
            Kind = FenceKind.Memo,
            MemoMode = MemoMode.Checklist,
            MemoFontSize = 13.5,
            Left = 896,
            Top = 64,
            Width = 340,
            Height = 320,
            TintColor = "#1E1B14",
            HeaderColor = "#2E2718",
            MemoChecklist =
            [
                new MemoChecklistItem { Text = "按住鼠标右键在桌面画框，可圈选图标新建围栏" },
                new MemoChecklistItem { Text = "按 Ctrl+Shift+Space 跨围栏秒搜文件与待办" },
                new MemoChecklistItem { Text = "在备忘录按 Ctrl+V 可直接粘贴截图贴图" }
            ]
        };

        return new AppSettings
        {
            EnableDoubleClickQuickHide = true,
            EnableSnapToGrid = true,
            GridSize = 16,
            EnableAcrylicBackdrop = true,
            StartWithWindows = false,
            AutoWatchDesktopForRules = false,
            OnboardingCompleted = false,
            Fences = [appsFence, docsFence, desktopPortal, todayMemo],
            Rules =
            [
                new AutoRule
                {
                    Name = "应用与快捷方式",
                    Extensions = ".lnk,.url,.exe,.bat,.cmd,.msi",
                    TargetFenceId = appsFence.Id
                },
                new AutoRule
                {
                    Name = "办公与文本文档",
                    Extensions = ".pdf,.doc,.docx,.xls,.xlsx,.ppt,.pptx,.txt,.md,.csv",
                    TargetFenceId = docsFence.Id
                },
                new AutoRule
                {
                    Name = "图片与音视频",
                    Extensions = ".png,.jpg,.jpeg,.gif,.webp,.svg,.mp4,.mp3,.wav",
                    TargetFenceId = docsFence.Id
                },
                new AutoRule
                {
                    Name = "压缩归档文件",
                    Extensions = ".zip,.7z,.rar,.tar,.gz",
                    TargetFenceId = docsFence.Id
                }
            ]
        };
    }

    private void TryBackupCorruptedConfig()
    {
        try
        {
            if (File.Exists(_configPath))
            {
                string backup = _configPath + $".bak.{DateTime.Now:yyyyMMddHHmmss}";
                File.Copy(_configPath, backup, overwrite: true);
            }
        }
        catch
        {
            // ignore
        }
    }

    private static ReadOnlySpan<byte> StripUtf8Bom(ReadOnlySpan<byte> utf8) =>
        utf8.StartsWith(Utf8Bom) ? utf8[3..] : utf8;

    private static bool ContainsAsciiCaseInsensitive(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> needle)
    {
        if (needle.IsEmpty || haystack.Length < needle.Length) return false;
        int limit = haystack.Length - needle.Length;
        for (int i = 0; i <= limit; i++)
        {
            bool match = true;
            for (int j = 0; j < needle.Length; j++)
            {
                byte a = haystack[i + j];
                byte b = needle[j];
                if (a == b) continue;
                byte la = (uint)(a - 'A') <= ('Z' - 'A') ? (byte)(a | 0x20) : a;
                byte lb = (uint)(b - 'A') <= ('Z' - 'A') ? (byte)(b | 0x20) : b;
                if (la != lb)
                {
                    match = false;
                    break;
                }
            }
            if (match) return true;
        }
        return false;
    }
}
