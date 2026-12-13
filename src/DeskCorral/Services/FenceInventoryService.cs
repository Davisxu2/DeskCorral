using System.Globalization;
using System.IO;
using DeskCorral.Models;

namespace DeskCorral.Services;

/// <summary>
/// 面向 AI 助手（MCP / CLI）的只读围栏与桌面清单服务。
/// 纯逻辑、零 UI 依赖：运行中主程序、离线 CLI 回退与单元测试共用；绝不修改配置或磁盘文件，绝不返回本地绝对路径。
/// </summary>
public static class FenceInventoryService
{
    public const string OpListFences = "fence.listall";
    public const string OpListUnorganized = "desktop.listunorganized";
    public const string OpSearch = "fence.search";
    public const string OpReadMemo = "memo.read";
    public const string OpListLayouts = "layout.list";
    public const string OpListRules = "rule.list";
    public const string OpGetPreferences = "organize.getpreferences";
    /// <summary>显示器信息只能由运行中的主程序提供（离线 CLI 进程的 DPI 感知与主程序不同，坐标不可信）。</summary>
    public const string OpListDisplays = "display.list";

    public static bool IsDisplayListOp(string? op) => NormalizeOp(op) == OpListDisplays;
    public const int DefaultLimit = 200;
    public const int MaxLimit = 500;
    public const int DefaultSearchLimit = 20;
    public const int MaxSearchLimit = 50;
    public const int MaxMemoChars = 20000;

    public static bool IsInventoryOp(string? op) =>
        NormalizeOp(op) is OpListFences or OpListUnorganized or OpSearch or OpReadMemo or OpListLayouts or OpListRules or OpGetPreferences;

    /// <summary>该请求是否需要扫描桌面（主程序据此在后台线程预先扫描，避免阻塞 UI 线程）。</summary>
    public static bool NeedsDesktopScan(IpcCommandRequest request) =>
        NormalizeOp(request.Op) == OpListUnorganized;

    /// <summary>该请求是否为检索（可能扫描传送门目录：主程序应在 UI 线程取快照后到后台线程执行 <see cref="Search"/>）。</summary>
    public static bool IsSearch(IpcCommandRequest request) =>
        NormalizeOp(request.Op) == OpSearch;

    public static IpcCommandResponse Execute(
        AppSettings settings,
        IpcCommandRequest request,
        Func<IReadOnlyList<DesktopEntry>> desktopScan)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(desktopScan);

        return NormalizeOp(request.Op) switch
        {
            OpListFences => ListFences(settings, request),
            OpListUnorganized => ListUnorganized(settings, request, desktopScan()),
            OpSearch => Search(settings.Fences, request),
            OpReadMemo => ReadMemo(settings, request),
            OpListLayouts => ListLayouts(settings),
            OpListRules => ListRules(settings),
            OpGetPreferences => GetPreferences(settings),
            _ => new IpcCommandResponse { Ok = false, Error = $"不支持的操作：{request.Op}" }
        };
    }

    /// <summary>
    /// 列出显示器及每块屏上的围栏（按围栏中心点所在屏幕归属，屏外的归到最近的屏）。
    /// </summary>
    public static IpcCommandResponse ListDisplays(AppSettings settings, IReadOnlyList<Native.DisplayInfo> displays)
    {
        if (displays.Count == 0)
            return new IpcCommandResponse { Ok = false, Error = "无法读取显示器信息" };

        var dtos = displays.Select(d => new DisplayDto
        {
            Index = d.Index,
            IsPrimary = d.IsPrimary,
            Resolution = $"{d.PixelWidth}x{d.PixelHeight}",
            ScalePercent = d.ScalePercent,
            Bounds = ToRectDto(d.Bounds),
            WorkArea = ToRectDto(d.WorkArea)
        }).ToList();

        foreach (var fence in settings.Fences)
        {
            var center = new System.Windows.Point(fence.Left + fence.Width / 2, fence.Top + fence.Height / 2);
            int best = 0;
            double bestDistance = double.MaxValue;
            for (int i = 0; i < displays.Count; i++)
            {
                var b = displays[i].Bounds;
                double dx = Math.Max(0, Math.Max(b.Left - center.X, center.X - b.Right));
                double dy = Math.Max(0, Math.Max(b.Top - center.Y, center.Y - b.Bottom));
                double distance = dx * dx + dy * dy;
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = i;
                }
            }
            dtos[best].Fences.Add(new DisplayFenceDto { Id = fence.Id, Title = fence.Title });
        }

        return new IpcCommandResponse { Ok = true, Displays = dtos, TotalCount = dtos.Count };
    }

    private static RectDto ToRectDto(System.Windows.Rect r) =>
        new() { Left = r.Left, Top = r.Top, Width = r.Width, Height = r.Height };

    private static IpcCommandResponse GetPreferences(AppSettings settings)
    {
        string text = settings.AiOrganizePreferences ?? string.Empty;
        string status = settings.AllowAiOrganize
            ? (settings.AiOrganizeRequireConfirm ? "AI 整理已开启，执行前需用户确认" : "AI 整理已开启，执行前不再确认")
            : "用户已关闭 AI 整理：只能给建议，不能提交执行";
        return new IpcCommandResponse
        {
            Ok = true,
            Message = text.Length == 0 ? $"{status}；还没有保存过整理偏好" : status,
            Preferences = text
        };
    }

    /// <summary>
    /// 跨围栏检索（复用快搜引擎），只返回显示名、扩展名与所在位置，不返回路径。
    /// 传送门命中需要扫描目录：可在后台线程对 <see cref="FenceSearchService.SnapshotFences"/> 的快照调用。
    /// </summary>
    public static IpcCommandResponse Search(IReadOnlyList<FenceData> fences, IpcCommandRequest request)
    {
        string query = request.Text?.Trim() ?? string.Empty;
        if (query.Length == 0)
            return new IpcCommandResponse { Ok = false, Error = "检索关键词不能为空" };

        int limit = Math.Clamp(request.Limit ?? DefaultSearchLimit, 1, MaxSearchLimit);
        var results = FenceSearchService.Search(fences, query, limit, FenceSearchService.CreateCachedPortalItemLoader());
        var fenceById = fences.DistinctBy(f => f.Id).ToDictionary(f => f.Id, StringComparer.Ordinal);

        var hits = results
            .Where(r => r.Kind != FenceSearchResultKind.TranslationItem)
            .Select(r => new SearchHitDto
            {
                Kind = r.Kind switch
                {
                    FenceSearchResultKind.FileItem => "file",
                    FenceSearchResultKind.SubGroup => "group",
                    FenceSearchResultKind.MemoItem => "memo",
                    _ => "fence"
                },
                FenceId = r.FenceId,
                FenceTitle = r.FenceTitle,
                FenceKind = r.FenceKind.ToString(),
                Name = r.PrimaryText,
                Ext = r.Kind == FenceSearchResultKind.FileItem && !r.IsDirectory && !FenceItemHelper.IsWebUrl(r.TargetPath)
                    ? NullIfEmpty(Path.GetExtension(r.TargetPath)?.ToLowerInvariant())
                    : null,
                IsDir = r.Kind == FenceSearchResultKind.FileItem && r.IsDirectory ? true : null,
                GroupPath = ResolveGroupTitles(fenceById, r),
                MemoItemId = r.MemoItemId
            })
            .ToList();

        return new IpcCommandResponse { Ok = true, SearchHits = hits, TotalCount = hits.Count };
    }

    private static List<string>? ResolveGroupTitles(Dictionary<string, FenceData> fenceById, FenceSearchResult r)
    {
        if (r.GroupPathIds is not { Count: > 0 } ids || !fenceById.TryGetValue(r.FenceId, out var fence))
            return null;
        var (_, chain) = FenceItemHelper.ResolveGroupPath(fence.Items, ids);
        return chain.Count == 0 ? null : chain.Select(g => g.DisplayName).ToList();
    }

    private static IpcCommandResponse ReadMemo(AppSettings settings, IpcCommandRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Fence))
            return new IpcCommandResponse { Ok = false, Error = "请指定备忘录围栏的标题或 ID" };

        var memos = MatchFences(settings.Fences, request.Fence).Where(f => f.Kind == FenceKind.Memo).ToList();
        if (memos.Count == 0)
            return new IpcCommandResponse { Ok = false, Error = $"未找到备忘录围栏：{request.Fence.Trim()}" };
        if (memos.Count > 1)
            return new IpcCommandResponse { Ok = false, Error = $"有 {memos.Count} 个同名备忘录，请改用 ID（可先调用 fence_list 查看）" };

        var memo = memos[0];
        string text = memo.MemoMode == MemoMode.Checklist
            ? MemoContentConverter.ChecklistToText(memo.MemoChecklist)
            : memo.MemoText ?? string.Empty;
        bool truncated = text.Length > MaxMemoChars;

        return new IpcCommandResponse
        {
            Ok = true,
            Memo = new MemoContentDto
            {
                FenceId = memo.Id,
                Title = memo.Title ?? string.Empty,
                Mode = memo.MemoMode.ToString(),
                Text = truncated ? text[..MaxMemoChars] : text,
                Truncated = truncated ? true : null,
                AttachmentCount = memo.MemoAttachments?.Count ?? 0,
                UpdatedAt = FormatLocal(memo.MemoUpdatedAtUtc)
            }
        };
    }

    private static IpcCommandResponse ListLayouts(AppSettings settings)
    {
        var layouts = settings.LayoutSnapshots.Select(s => new LayoutSnapshotDto
        {
            Id = s.Id,
            Name = s.Name,
            CreatedAt = FormatLocal(s.CreatedAtUtc) ?? string.Empty,
            FenceCount = s.Fences.Count
        }).ToList();
        return new IpcCommandResponse { Ok = true, LayoutSnapshots = layouts, TotalCount = layouts.Count };
    }

    private static IpcCommandResponse ListRules(AppSettings settings)
    {
        var titleById = settings.Fences.DistinctBy(f => f.Id).ToDictionary(f => f.Id, f => f.Title, StringComparer.Ordinal);
        var rules = settings.Rules.Select(r => new AutoRuleDto
        {
            Id = r.Id,
            Name = r.Name,
            IsEnabled = r.IsEnabled,
            Extensions = NullIfEmpty(r.Extensions),
            NameContains = NullIfEmpty(r.NameContains),
            TargetFenceId = r.TargetFenceId,
            // null 表示目标围栏已被删除，规则不会生效
            TargetFenceTitle = titleById.GetValueOrDefault(r.TargetFenceId)
        }).ToList();
        return new IpcCommandResponse
        {
            Ok = true,
            Rules = rules,
            TotalCount = rules.Count,
            AutoWatchDesktopForRules = settings.AutoWatchDesktopForRules
        };
    }

    private static string NormalizeOp(string? op) => (op ?? string.Empty).Trim().ToLowerInvariant();

    private static List<FenceData> MatchFences(IEnumerable<FenceData> fences, string key)
    {
        key = key.Trim();
        return fences
            .Where(f => string.Equals(f.Id, key, StringComparison.Ordinal) ||
                        string.Equals(f.Title?.Trim(), key, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private static string? FormatLocal(DateTime? utc) =>
        utc is { } t && t != default
            ? DateTime.SpecifyKind(t, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture)
            : null;

    private static IpcCommandResponse ListFences(AppSettings settings, IpcCommandRequest request)
    {
        IEnumerable<FenceData> fences = settings.Fences;
        if (!string.IsNullOrWhiteSpace(request.Fence))
        {
            var matched = MatchFences(settings.Fences, request.Fence);
            if (matched.Count == 0)
                return new IpcCommandResponse { Ok = false, Error = $"未找到围栏：{request.Fence.Trim()}" };
            fences = matched;
        }

        bool includeItems = request.IncludeItems == true;
        var infos = fences.Select(f => BuildFenceInfo(f, includeItems)).ToList();
        return new IpcCommandResponse
        {
            Ok = true,
            FenceInfos = infos,
            TotalCount = infos.Count
        };
    }

    private static FenceInfoDto BuildFenceInfo(FenceData fence, bool includeItems)
    {
        var dto = new FenceInfoDto
        {
            Id = fence.Id,
            Title = fence.Title ?? string.Empty,
            Kind = fence.Kind.ToString(),
            IsLocked = fence.IsLocked,
            IsRolledUp = fence.IsRolledUp,
            Left = Math.Round(fence.Left, 1),
            Top = Math.Round(fence.Top, 1),
            Width = Math.Round(fence.Width, 1),
            Height = Math.Round(fence.Height, 1),
            TintColor = fence.TintColor,
            HeaderColor = fence.HeaderColor,
            Opacity = Math.Round(fence.BackgroundOpacity, 2)
        };

        switch (fence.Kind)
        {
            case FenceKind.Custom:
            {
                var (entryCount, groupCount) = FenceItemHelper.CountEntriesAndGroups(fence.Items);
                dto.ItemCount = entryCount;
                dto.GroupCount = groupCount;
                if (includeItems)
                    dto.Items = fence.Items.Select(BuildItem).ToList();
                break;
            }
            case FenceKind.FolderPortal:
                dto.PortalFolderName = GetFolderName(fence.PortalPath);
                break;
            case FenceKind.Memo:
                dto.ItemCount = fence.MemoChecklist?.Count ?? 0;
                break;
        }

        return dto;
    }

    private static FenceItemDto BuildItem(FenceItem item)
    {
        if (item.IsGroup)
        {
            return new FenceItemDto
            {
                Ref = item.Id,
                Name = item.DisplayName,
                IsGroup = true,
                Children = (item.Children ?? []).Select(BuildItem).ToList()
            };
        }

        bool isUrl = FenceItemHelper.IsWebUrl(item.TargetPath);
        return new FenceItemDto
        {
            Ref = item.Id,
            Name = item.DisplayName,
            Ext = isUrl || item.IsDirectory ? null : NullIfEmpty(Path.GetExtension(item.TargetPath)?.ToLowerInvariant()),
            IsDir = item.IsDirectory ? true : null,
            IsUrl = isUrl ? true : null
        };
    }

    private static IpcCommandResponse ListUnorganized(
        AppSettings settings,
        IpcCommandRequest request,
        IReadOnlyList<DesktopEntry> desktop)
    {
        var organized = new HashSet<string>(
            settings.Fences
                .Where(f => f.Kind == FenceKind.Custom)
                .SelectMany(f => FenceItemHelper.EnumerateAllEntries(f.Items))
                .Select(i => NormalizePath(i.TargetPath))
                .Where(p => p.Length > 0),
            StringComparer.OrdinalIgnoreCase);

        // 已被映射为文件夹传送门的桌面文件夹也视为已收纳
        foreach (var portal in settings.Fences.Where(f => f.Kind == FenceKind.FolderPortal))
        {
            string p = NormalizePath(portal.PortalPath);
            if (p.Length > 0)
                organized.Add(p);
        }

        var pending = desktop
            .Where(e => !organized.Contains(NormalizePath(e.FullPath)))
            .ToList();

        int limit = Math.Clamp(request.Limit ?? DefaultLimit, 1, MaxLimit);
        int offset = 0;
        if (!string.IsNullOrWhiteSpace(request.Cursor) &&
            (!int.TryParse(request.Cursor, NumberStyles.None, CultureInfo.InvariantCulture, out offset) || offset < 0))
        {
            return new IpcCommandResponse { Ok = false, Error = $"无效的分页游标：{request.Cursor}" };
        }

        var page = pending.Skip(offset).Take(limit).Select(ToDto).ToList();
        int next = offset + page.Count;
        return new IpcCommandResponse
        {
            Ok = true,
            DesktopEntries = page,
            TotalCount = pending.Count,
            NextCursor = next < pending.Count ? next.ToString(CultureInfo.InvariantCulture) : null
        };
    }

    private static DesktopEntryDto ToDto(DesktopEntry e) => new()
    {
        Ref = DesktopRef.For(e.FullPath),
        Name = e.Name,
        Ext = NullIfEmpty(e.Extension),
        IsDir = e.IsDirectory,
        SizeBytes = e.IsDirectory ? null : e.SizeBytes,
        ModifiedAt = FormatLocal(e.LastWriteUtc),
        Location = e.Location
    };

    private static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;
        return path.Trim().TrimEnd('\\', '/');
    }

    private static string? GetFolderName(string? path)
    {
        string p = NormalizePath(path);
        if (p.Length == 0) return null;
        string name = Path.GetFileName(p);
        return string.IsNullOrEmpty(name) ? p.TrimEnd(':') : name;
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;
}
