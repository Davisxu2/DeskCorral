using System.IO;
using DeskCorral.Models;

namespace DeskCorral.Services;

public enum OnboardingProfile
{
    Office = 0,
    Student = 1,
    /// <summary>用户手动增减过分类勾选：保留当前勾选状态，不按模板重置。</summary>
    Custom = 2
}

public sealed record OnboardingCategory(
    string Key,
    string RuleName,
    string FenceTitle,
    string Description,
    string Extensions,
    bool DefaultInOffice,
    bool DefaultInStudent);

/// <summary>
/// 自动归类规则引擎：按后缀与名称关键词将文件无损归类到目标自定义围栏中。
/// 不会移动或删除原始文件，保证桌面文件安全。
/// </summary>
public static class AutoRuleEngine
{
    public sealed record OrganizeResult(int AddedCount, HashSet<string> AffectedFenceIds);
    public sealed record RulePreset(string Name, string Extensions, string NameContains, string SuggestedFenceTitle);

    public static IReadOnlyList<OnboardingCategory> OnboardingCategories { get; } =
    [
        new("apps", "常用软件与快捷方式", "常用程序", "快捷方式与常用启动图标 (.lnk / .url / .exe)", ".lnk,.url,.exe", DefaultInOffice: true, DefaultInStudent: true),
        new("docs", "文档与阅读资料", "文档与资料", "PDF、Word、Markdown 与文本资料 (.pdf / .docx / .txt)", ".pdf,.doc,.docx,.txt,.md,.rtf", DefaultInOffice: true, DefaultInStudent: true),
        new("sheets", "表格与演示课件", "表格与汇报", "Excel 报表、CSV 与 PPT 演示文稿 (.xlsx / .pptx)", ".xls,.xlsx,.csv,.ppt,.pptx", DefaultInOffice: true, DefaultInStudent: true),
        new("images", "图片与屏幕截图", "图片与素材", "PNG、JPG 截图与设计图片 (.png / .jpg / .webp)", ".png,.jpg,.jpeg,.webp,.gif,.bmp,.svg", DefaultInOffice: true, DefaultInStudent: false),
        new("media", "音视频与课程录屏", "音视频资料", "教学录屏、视频与音频素材 (.mp4 / .mkv / .mp3)", ".mp4,.mov,.mkv,.mp3,.wav,.flac", DefaultInOffice: false, DefaultInStudent: true),
        new("archives", "压缩包与安装包", "下载与安装包", "归档压缩包与安装镜像 (.zip / .7z / .rar / .msi)", ".zip,.7z,.rar,.tar,.gz,.msi,.iso", DefaultInOffice: true, DefaultInStudent: true),
        // "folder" 令牌仅命中目录（见 MatchesExtensions），普通文件不受影响
        new("folders", "桌面文件夹", "文件夹", "桌面上的各级文件夹快捷引用 (folder)", "folder", DefaultInOffice: true, DefaultInStudent: false)
    ];

    /// <summary>
    /// 纯干跑预览：统计指定目录中尚未入栏的文件在勾选分类下各会命中多少项（绝不修改任何配置或磁盘文件）。
    /// </summary>
    public static Dictionary<string, int> PreviewOnboardingMatches(
        IEnumerable<string> directories,
        AppSettings currentSettings,
        IEnumerable<OnboardingCategory> selectedCategories) =>
        PreviewCandidates(directories.SelectMany(EnumerateCandidates), currentSettings, selectedCategories);

    internal static Dictionary<string, int> PreviewCandidates(
        IEnumerable<Candidate> candidates, AppSettings currentSettings, IEnumerable<OnboardingCategory> selectedCategories)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var active = selectedCategories.ToList();
        foreach (var cat in active)
        {
            counts[cat.Key] = 0;
        }
        if (active.Count == 0)
            return counts;

        var existingPaths = new HashSet<string>(
            currentSettings.Fences
                .Where(f => f.Kind == FenceKind.Custom)
                .SelectMany(f => FenceItemHelper.EnumerateAllEntries(f.Items))
                .Select(i => i.TargetPath),
            StringComparer.OrdinalIgnoreCase);

        var tempRules = active
            .Select(c => new AutoRule
            {
                Id = c.Key,
                Name = c.RuleName,
                Extensions = c.Extensions,
                TargetFenceId = c.Key,
                IsEnabled = true
            })
            .ToList();

        var seenCandidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in candidates)
        {
            if (!seenCandidates.Add(candidate.TargetPath) || existingPaths.Contains(candidate.TargetPath)) continue;
            var matched = MatchRule(candidate.TargetPath, candidate.IsDirectory, tempRules);
            if (matched != null && counts.ContainsKey(matched.TargetFenceId))
                counts[matched.TargetFenceId]++;
        }

        return counts;
    }

    /// <summary>首启预置规则（名称 → 出厂后缀）。仅当规则仍保持出厂状态时才视为可被向导替换。</summary>
    private static readonly Dictionary<string, string> DefaultPresetRules = new(StringComparer.OrdinalIgnoreCase)
    {
        ["应用与快捷方式"] = ".lnk,.url,.exe,.bat,.cmd,.msi",
        ["办公与文本文档"] = ".pdf,.doc,.docx,.xls,.xlsx,.ppt,.pptx,.txt,.md,.csv",
        ["图片与音视频"] = ".png,.jpg,.jpeg,.gif,.webp,.svg,.mp4,.mp3,.wav",
        ["压缩归档文件"] = ".zip,.7z,.rar,.tar,.gz"
    };

    /// <summary>规则名与后缀集合都与出厂预置一致、且未加名称关键词时，才是“未经用户改动”的默认规则。</summary>
    public static bool IsUnmodifiedDefaultPresetRule(AutoRule rule)
    {
        if (rule == null || string.IsNullOrWhiteSpace(rule.Name) ||
            !DefaultPresetRules.TryGetValue(rule.Name.Trim(), out string? defaultExtensions))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(rule.NameContains))
            return false;

        return NormalizeExtensionSet(rule.Extensions).SetEquals(NormalizeExtensionSet(defaultExtensions));
    }

    private static HashSet<string> NormalizeExtensionSet(string? extensions) =>
        new(
            (extensions ?? string.Empty)
                .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
                .Select(e => e.Trim().TrimStart('*'))
                .Select(e => e.StartsWith('.') ? e : "." + e),
            StringComparer.OrdinalIgnoreCase);

    private static readonly string[] DefaultTodayMemoTips =
    [
        "按住鼠标右键在桌面画框，可圈选图标新建围栏",
        "按 Ctrl+Shift+Space 跨围栏秒搜文件与待办",
        "在备忘录按 Ctrl+V 可直接粘贴截图贴图"
    ];

    /// <summary>
    /// 应用用户勾选的向导分类：自动补建缺失围栏与规则（优先排在默认重叠规则之前），可选保留或移除默认「今日待办」备忘录，并执行无损归类。
    /// </summary>
    public static OrganizeResult ApplyOnboardingCategories(
        AppSettings settings,
        IEnumerable<string> directories,
        IReadOnlyList<OnboardingCategory> selectedCategories,
        bool ensureTodayMemo) =>
        ApplyOnboardingCandidates(settings, directories.SelectMany(EnumerateCandidates), selectedCategories, ensureTodayMemo);

    internal static OrganizeResult ApplyOnboardingCandidates(
        AppSettings settings, IEnumerable<Candidate> candidates,
        IReadOnlyList<OnboardingCategory> selectedCategories, bool ensureTodayMemo)
    {
        var affectedFences = new HashSet<string>(StringComparer.Ordinal);

        // 当通过向导重新定制分类时，清理仍保持出厂状态的首启预置重叠规则，避免截胡新分类（如 .xlsx/.png/.zip）；
        // 用户改过后缀或关键词的同名规则一律保留
        if (selectedCategories.Count > 0)
        {
            settings.Rules.RemoveAll(IsUnmodifiedDefaultPresetRule);
        }

        var orderedWizardRules = new List<AutoRule>(selectedCategories.Count);
        foreach (var cat in selectedCategories)
        {
            var fence = settings.Fences.FirstOrDefault(f =>
                f.Kind == FenceKind.Custom &&
                string.Equals(f.Title, cat.FenceTitle, StringComparison.OrdinalIgnoreCase));

            if (fence == null)
            {
                fence = new FenceData
                {
                    Title = cat.FenceTitle,
                    Kind = FenceKind.Custom,
                    Width = 360,
                    Height = 256,
                    TintColor = !string.IsNullOrWhiteSpace(settings.DefaultTintColor) ? settings.DefaultTintColor : "#151A24",
                    HeaderColor = !string.IsNullOrWhiteSpace(settings.DefaultHeaderColor) ? settings.DefaultHeaderColor : "#1F293B",
                    BackgroundOpacity = settings.DefaultBackgroundOpacity ?? FencePalette.DefaultOpacity
                };
                settings.Fences.Add(fence);
                affectedFences.Add(fence.Id);
            }

            var rule = settings.Rules.FirstOrDefault(r =>
                string.Equals(r.Name, cat.RuleName, StringComparison.OrdinalIgnoreCase) ||
                (string.Equals(r.TargetFenceId, fence.Id, StringComparison.Ordinal) &&
                 string.Equals(r.Extensions, cat.Extensions, StringComparison.OrdinalIgnoreCase)));

            if (rule == null)
            {
                rule = new AutoRule
                {
                    Name = cat.RuleName,
                    Extensions = cat.Extensions,
                    TargetFenceId = fence.Id,
                    IsEnabled = true
                };
            }
            else
            {
                settings.Rules.Remove(rule);
                rule.Extensions = cat.Extensions;
                rule.TargetFenceId = fence.Id;
                rule.IsEnabled = true;
            }
            orderedWizardRules.Add(rule);
        }

        // 将向导规则置顶，保证优先于任何剩余自定义或通用规则
        if (orderedWizardRules.Count > 0)
        {
            settings.Rules.InsertRange(0, orderedWizardRules);
        }

        if (ensureTodayMemo)
        {
            if (!settings.Fences.Any(f => f.Kind == FenceKind.Memo))
            {
                var memo = new FenceData
                {
                    Title = "今日待办",
                    Kind = FenceKind.Memo,
                    MemoMode = MemoMode.Checklist,
                    MemoFontSize = 13.5,
                    Width = 340,
                    Height = 320,
                    TintColor = !string.IsNullOrWhiteSpace(settings.DefaultTintColor) ? settings.DefaultTintColor : "#1E1B14",
                    HeaderColor = !string.IsNullOrWhiteSpace(settings.DefaultHeaderColor) ? settings.DefaultHeaderColor : "#2E2718",
                    BackgroundOpacity = settings.DefaultBackgroundOpacity ?? FencePalette.DefaultOpacity,
                    MemoChecklist =
                    [
                        new MemoChecklistItem { Text = DefaultTodayMemoTips[0] },
                        new MemoChecklistItem { Text = DefaultTodayMemoTips[1] },
                        new MemoChecklistItem { Text = DefaultTodayMemoTips[2] }
                    ]
                };
                settings.Fences.Add(memo);
                affectedFences.Add(memo.Id);
            }
        }
        else
        {
            // 用户明确取消勾选“保留今日待办”时，仅移除未曾被用户改写过的默认新手「今日待办」围栏
            settings.Fences.RemoveAll(f =>
                f.Kind == FenceKind.Memo &&
                string.Equals(f.Title, "今日待办", StringComparison.Ordinal) &&
                string.IsNullOrWhiteSpace(f.MemoText) &&
                (f.MemoAttachments == null || f.MemoAttachments.Count == 0) &&
                f.MemoChecklist.All(item => DefaultTodayMemoTips.Contains(item.Text, StringComparer.Ordinal)));
        }

        var res = OrganizeCandidates(candidates, settings);
        affectedFences.UnionWith(res.AffectedFenceIds);
        return new OrganizeResult(res.AddedCount, affectedFences);
    }

    /// <summary>
    /// 常用一键归类规则预设模板，降低新用户手工输入后缀的门槛。
    /// </summary>
    public static IReadOnlyList<RulePreset> PresetTemplates { get; } =
    [
        new("常用快捷方式", ".lnk,.url,.exe", "", "常用程序"),
        new("办公文档", ".pdf,.doc,.docx,.xls,.xlsx,.ppt,.pptx,.txt,.md,.csv", "", "文档与资料"),
        new("图片与截图", ".png,.jpg,.jpeg,.webp,.gif,.bmp,.svg", "", "图片与素材"),
        new("压缩包与安装包", ".zip,.rar,.7z,.tar,.gz,.msi,.iso", "", "下载与安装包"),
        new("桌面文件夹", "folder", "", "项目与文件夹")
    ];

    /// <summary>
    /// 匹配第一条启用的规则。
    /// </summary>
    public static AutoRule? MatchRule(string filePath, bool isDirectory, IEnumerable<AutoRule> rules)
    {
        string fileName = Path.GetFileName(filePath);
        string ext = isDirectory ? string.Empty : Path.GetExtension(filePath);

        foreach (var rule in rules)
        {
            if (!rule.IsEnabled || string.IsNullOrWhiteSpace(rule.TargetFenceId))
                continue;

            if (!MatchesExtensions(ext, isDirectory, rule.Extensions))
                continue;

            if (!MatchesNameKeywords(fileName, rule.NameContains))
                continue;

            return rule;
        }

        return null;
    }

    /// <summary>
    /// 扫描指定目录（如桌面），按规则将匹配的条目归类至对应自定义围栏（自动去重）。
    /// </summary>
    public static OrganizeResult OrganizeDirectory(string directoryPath, AppSettings settings) =>
        OrganizeCandidates(EnumerateCandidates(directoryPath), settings);

    internal readonly record struct Candidate(string TargetPath, bool IsDirectory)
    {
        public string Name => Path.GetFileName(TargetPath);
    }

    private static IEnumerable<Candidate> EnumerateCandidates(string directoryPath) =>
        EnumerateCandidates(directoryPath, CancellationToken.None);

    private static IEnumerable<Candidate> EnumerateCandidates(string directoryPath, CancellationToken token) =>
        FolderPortalService.EnumerateEntries(directoryPath, showHiddenFiles: false, token)
            .Select(info => new Candidate(info.FullName, info is DirectoryInfo));

    internal static Task<List<Candidate>> ScanAsync(IEnumerable<string> directories, CancellationToken token) =>
        Task.Run(() => directories.SelectMany(dir => EnumerateCandidates(dir, token)).ToList(), token);

    internal static OrganizeResult OrganizeCandidates(IEnumerable<Candidate> items, AppSettings settings)
    {
        var affectedFences = new HashSet<string>(StringComparer.Ordinal);
        int added = 0;
        var fenceLookup = settings.Fences
            .Where(f => f.Kind == FenceKind.Custom)
            .ToDictionary(f => f.Id, StringComparer.Ordinal);

        // 收集所有自定义围栏（含虚拟子组内）中已存在的路径，避免重复归类
        var existingPaths = new HashSet<string>(
            fenceLookup.Values.SelectMany(f => FenceItemHelper.EnumerateAllEntries(f.Items)).Select(i => i.TargetPath),
            StringComparer.OrdinalIgnoreCase);

        // 只排序实际新增的条目；显示数量上限不应影响规则和预览。
        var additions = new List<(Candidate Item, FenceData Target)>();
        foreach (var candidate in items)
        {
            if (existingPaths.Contains(candidate.TargetPath))
                continue;

            var matched = MatchRule(candidate.TargetPath, candidate.IsDirectory, settings.Rules);
            if (matched == null)
                continue;

            if (!fenceLookup.TryGetValue(matched.TargetFenceId, out var targetFence))
                continue;

            additions.Add((candidate, targetFence));
            existingPaths.Add(candidate.TargetPath);
        }

        foreach (var (candidate, targetFence) in additions.OrderByDescending(a => a.Item.IsDirectory)
                     .ThenBy(a => a.Item.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            targetFence.Items.Add(new FenceItem
            {
                DisplayName = FolderPortalService.GetFriendlyDisplayName(candidate.Name, candidate.IsDirectory),
                TargetPath = candidate.TargetPath,
                IsDirectory = candidate.IsDirectory
            });
            affectedFences.Add(targetFence.Id);
            added++;
        }

        return new OrganizeResult(added, affectedFences);
    }

    /// <summary>
    /// 尝试对单个新增文件执行规则归类（用于桌面实时监听）。
    /// </summary>
    public static string? TryRouteSinglePath(string fullPath, AppSettings settings)
    {
        return OrganizeCandidates(ProbePaths([fullPath], CancellationToken.None), settings)
            .AffectedFenceIds.FirstOrDefault();
    }

    internal static List<Candidate> ProbePaths(IEnumerable<string> paths, CancellationToken token)
    {
        var candidates = new List<Candidate>();
        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(path)) continue;
            try
            {
                var info = new FileInfo(path);
                var attributes = info.Attributes;
                if (attributes == (FileAttributes)(-1) || FolderPortalService.ShouldIgnore(info, false))
                    continue;
                candidates.Add(new Candidate(path, (attributes & FileAttributes.Directory) != 0));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                System.Diagnostics.Trace.TraceWarning("无法读取新增桌面条目：{0}", ex.Message);
            }
        }
        return candidates;
    }

    private static bool MatchesExtensions(string extension, bool isDirectory, string ruleExtensions)
    {
        if (string.IsNullOrWhiteSpace(ruleExtensions))
            return true;

        var tokens = ruleExtensions.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return true;

        foreach (string rawToken in tokens)
        {
            string token = rawToken.Trim();
            if (token == "*") return true;
            if (isDirectory)
            {
                if (token.Equals("folder", StringComparison.OrdinalIgnoreCase) ||
                    token.Equals("dir", StringComparison.OrdinalIgnoreCase))
                    return true;
                continue;
            }

            string normalized = token.StartsWith('.') ? token : "." + token;
            if (extension.Equals(normalized, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static bool MatchesNameKeywords(string fileName, string nameContains)
    {
        if (string.IsNullOrWhiteSpace(nameContains))
            return true;

        var keywords = nameContains.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries);
        foreach (string raw in keywords)
        {
            string kw = raw.Trim();
            if (kw.Length > 0 && fileName.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}
