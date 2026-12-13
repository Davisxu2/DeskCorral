using System.Windows;
using DeskCorral.Models;

namespace DeskCorral.Services;

public sealed record OrganizeRunResult(
    OrganizeReportDto Report,
    OrganizeUndoLog UndoLog,
    HashSet<string> TouchedFenceIds,
    HashSet<string> PlacedFenceIds,
    HashSet<string> StyledFenceIds);

public sealed record OrganizeUndoResult(
    int RevertedCount,
    List<string> Notes,
    HashSet<string> TouchedFenceIds,
    HashSet<string> PlacedFenceIds,
    HashSet<string> StyledFenceIds);

/// <summary>
/// AI 围栏整理计划的校验、执行与撤销（纯逻辑、零 UI 依赖，可单测）。
/// 只修改围栏结构与自动归类规则，绝不移动、复制、删除或重命名任何磁盘文件。
/// 预览与执行走同一条代码路径：预览是在配置的深拷贝上“执行”一遍，保证用户确认的内容就是实际会发生的内容。
/// </summary>
public static class OrganizePlanService
{
    public const string OpPlan = "organize.plan";
    public const string OpApply = "organize.apply";
    public const string OpUndo = "organize.undo";
    public const string OpSetPreferences = "organize.setpreferences";

    public const int MaxOperations = 500;
    public const int MaxNewFences = 12;
    public const int MaxNewRules = 20;
    public const int MaxTitleLength = 40;
    public const int MaxPreferencesLength = 2000;
    public const int MaxChangeLines = 60;
    public const double DefaultFenceWidth = 368;
    public const double DefaultFenceHeight = 256;
    private const int MaxOverlapNotes = 10;

    /// <summary>需要主程序在运行（内存中的计划、确认弹窗）的写入类操作。</summary>
    public static bool IsOrganizeOp(string? op) =>
        Normalize(op) is OpPlan or OpApply or OpUndo or OpSetPreferences;

    public static bool NeedsDesktopScan(string? op) =>
        Normalize(op) is OpPlan or OpApply;

    /// <summary>计划整体是否可接受（数量上限等）；返回 null 表示通过。</summary>
    public static string? ValidateShape(OrganizePlanInput? plan)
    {
        if (plan?.Operations is not { Count: > 0 } ops)
            return "整理计划里没有任何操作";
        if (ops.Count > MaxOperations)
            return $"一次最多 {MaxOperations} 条操作，当前 {ops.Count} 条，请拆成几次";
        return null;
    }

    /// <summary>在配置的深拷贝上试运行，得到“如果现在执行会发生什么”，不改动传入的配置。</summary>
    public static OrganizeReportDto Preview(
        AppSettings settings,
        OrganizePlanInput plan,
        IReadOnlyList<DesktopEntry> desktop,
        IReadOnlyList<Rect> monitorWorkAreas)
    {
        var clone = ConfigFileStore.TryDeserializeUtf8(ConfigFileStore.SerializeToUtf8Bytes(settings))
                    ?? throw new InvalidOperationException("无法复制当前配置");
        return Run(clone, plan, desktop, monitorWorkAreas, (title, bounds) =>
        {
            var fence = new FenceData { Title = title, Kind = FenceKind.Custom };
            if (bounds is { } b)
            {
                fence.Left = b.Left;
                fence.Top = b.Top;
                fence.Width = b.Width;
                fence.Height = b.Height;
            }
            clone.Fences.Add(fence);
            return fence;
        }).Report;
    }

    /// <summary>
    /// 执行计划。每条操作在执行时按当前状态重新校验，失效的跳过并记录原因，不会让整份计划失败。
    /// </summary>
    /// <param name="monitorWorkAreas">各显示器可用工作区（DIP）：指定的位置会被收进屏幕内。</param>
    /// <param name="createFence">新建自定义围栏（标题、可选位置；主程序里会同时建窗，测试中只加进配置）。</param>
    public static OrganizeRunResult Run(
        AppSettings settings,
        OrganizePlanInput plan,
        IReadOnlyList<DesktopEntry> desktop,
        IReadOnlyList<Rect> monitorWorkAreas,
        Func<string, Rect?, FenceData> createFence)
    {
        var ctx = new RunContext(settings, desktop, monitorWorkAreas, createFence);
        var ops = plan.Operations ?? [];
        for (int i = 0; i < ops.Count; i++)
        {
            var op = ops[i];
            string? error = Normalize(op?.Op) switch
            {
                "create_fence" => ctx.CreateFence(op!),
                "create_group" => ctx.CreateGroup(op!),
                "add" => ctx.Add(op!),
                "move" => ctx.Move(op!),
                "create_rule" => ctx.CreateRule(op!),
                "place" => ctx.Place(op!),
                "style" => ctx.Style(op!),
                _ => $"不支持的操作：{op?.Op}（只支持 create_fence / create_group / add / move / create_rule / place / style）"
            };
            if (error != null)
                ctx.Skipped.Add(new OrganizeCheckDto { Index = i, Op = op?.Op, Reason = error });
        }

        var log = ctx.Log;
        log.Summary = string.IsNullOrWhiteSpace(plan.Summary) ? "AI 整理" : plan.Summary.Trim();
        var report = new OrganizeReportDto
        {
            Summary = log.Summary,
            CreatedFences = log.CreatedFenceIds.Count,
            CreatedGroups = log.CreatedGroups.Count,
            AddedItems = log.AddedItems.Count,
            MovedItems = log.MovedItems.Count,
            CreatedRules = log.CreatedRuleIds.Count,
            PlacedFences = ctx.PlaceCount,
            StyledFences = ctx.Styled.Count,
            Skipped = ctx.Skipped.Count,
            SkippedOperations = ctx.Skipped.Count > 0 ? ctx.Skipped : null,
            Changes = ctx.Changes.Count > 0 ? ctx.Changes.Take(MaxChangeLines).ToList() : null
        };
        var notes = new List<string>();
        if (ctx.Changes.Count > MaxChangeLines)
            notes.Add($"另有 {ctx.Changes.Count - MaxChangeLines} 条变更未列出");
        notes.AddRange(ctx.FindOverlaps());
        report.Notes = notes.Count > 0 ? notes : null;
        return new OrganizeRunResult(report, log, ctx.Touched, ctx.Placed, ctx.Styled);
    }

    public static bool HasEffect(OrganizeReportDto r) =>
        r.CreatedFences + r.CreatedGroups + r.AddedItems + r.MovedItems + r.CreatedRules + r.PlacedFences + r.StyledFences > 0;

    /// <summary>
    /// 把一个矩形收进某块显示器的工作区：选中心点所在（否则重叠最多、再否则最近）的屏幕，
    /// 尺寸夹在 [最小尺寸, 工作区] 之间，位置夹在工作区内。没有屏幕信息时只保证最小尺寸。
    /// </summary>
    public static Rect FitToMonitors(Rect r, IReadOnlyList<Rect> monitorWorkAreas)
    {
        double minW = FenceLayoutEngine.DefaultMinWidth, minH = FenceLayoutEngine.DefaultMinHeight;
        if (monitorWorkAreas.Count == 0)
            return new Rect(Math.Round(r.Left), Math.Round(r.Top), Math.Round(Math.Max(minW, r.Width)), Math.Round(Math.Max(minH, r.Height)));

        var center = new Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
        Rect m = monitorWorkAreas.FirstOrDefault(a => a.Contains(center));
        if (m.IsEmpty || m.Width <= 0)
        {
            m = monitorWorkAreas
                .Select(a => (Area: a, Overlap: Rect.Intersect(a, r) is { IsEmpty: false } i ? i.Width * i.Height : 0,
                              Distance: Math.Pow(a.Left + a.Width / 2 - center.X, 2) + Math.Pow(a.Top + a.Height / 2 - center.Y, 2)))
                .OrderByDescending(x => x.Overlap).ThenBy(x => x.Distance)
                .First().Area;
        }

        double w = Math.Clamp(r.Width, Math.Min(minW, m.Width), m.Width);
        double h = Math.Clamp(r.Height, Math.Min(minH, m.Height), m.Height);
        double left = Math.Clamp(r.Left, m.Left, m.Right - w);
        double top = Math.Clamp(r.Top, m.Top, m.Bottom - h);
        return new Rect(Math.Round(left), Math.Round(top), Math.Round(w), Math.Round(h));
    }

    /// <summary>一行人话摘要，例如“新建 3 个围栏、收纳 27 项、新建 2 条规则；跳过 1 项”。</summary>
    public static string DescribeCounts(OrganizeReportDto r)
    {
        var parts = new List<string>();
        if (r.CreatedFences > 0) parts.Add($"新建 {r.CreatedFences} 个围栏");
        if (r.CreatedGroups > 0) parts.Add($"新建 {r.CreatedGroups} 个子组");
        if (r.AddedItems > 0) parts.Add($"收纳 {r.AddedItems} 项");
        if (r.MovedItems > 0) parts.Add($"移动 {r.MovedItems} 项");
        if (r.CreatedRules > 0) parts.Add($"新建 {r.CreatedRules} 条规则");
        if (r.PlacedFences > 0) parts.Add($"调整 {r.PlacedFences} 个围栏的位置");
        if (r.StyledFences > 0) parts.Add($"修改 {r.StyledFences} 个围栏的配色");
        string text = parts.Count > 0 ? string.Join("、", parts) : "没有可执行的变更";
        return r.Skipped > 0 ? $"{text}；跳过 {r.Skipped} 项" : text;
    }

    /// <summary>
    /// 按逆操作日志撤销一次整理：删规则 → 移回被移动的条目 → 移除收纳进来的引用 → 删除已经空了的新子组和新围栏。
    /// 用户之后往新围栏 / 新子组里加过东西的，保留不删并在 Notes 里说明。
    /// </summary>
    public static OrganizeUndoResult Undo(AppSettings settings, OrganizeUndoLog log, Action<string> deleteFence)
    {
        var notes = new List<string>();
        var touched = new HashSet<string>(StringComparer.Ordinal);
        var placed = new HashSet<string>(StringComparer.Ordinal);
        var styled = new HashSet<string>(StringComparer.Ordinal);
        int reverted = 0;

        for (int i = log.StyledFences.Count - 1; i >= 0; i--)
        {
            var record = log.StyledFences[i];
            var fence = settings.Fences.FirstOrDefault(f => f.Id == record.FenceId);
            if (fence == null) continue;
            if (!SameColor(fence.TintColor, record.ToTint) || !SameColor(fence.HeaderColor, record.ToHeader) ||
                Math.Abs(fence.BackgroundOpacity - record.ToOpacity) > 0.005)
            {
                notes.Add($"围栏「{fence.Title}」的配色之后被你改过，保留当前配色");
                continue;
            }
            fence.TintColor = record.FromTint;
            fence.HeaderColor = record.FromHeader;
            fence.BackgroundOpacity = record.FromOpacity;
            if (fence.Kind == FenceKind.Clock)
                fence.ClockPureBlackCard = record.FromClockPureBlack;
            styled.Add(fence.Id);
            reverted++;
        }

        reverted += settings.Rules.RemoveAll(r => log.CreatedRuleIds.Contains(r.Id));

        for (int i = log.PlacedFences.Count - 1; i >= 0; i--)
        {
            var record = log.PlacedFences[i];
            var fence = settings.Fences.FirstOrDefault(f => f.Id == record.FenceId);
            if (fence == null) continue;
            if (!SameBounds(fence, record.To))
            {
                notes.Add($"围栏「{fence.Title}」之后被你挪过位置，保留在当前位置");
                continue;
            }
            fence.Left = record.From.Left;
            fence.Top = record.From.Top;
            fence.Width = record.From.Width;
            fence.Height = record.From.Height;
            placed.Add(fence.Id);
            reverted++;
        }

        for (int i = log.MovedItems.Count - 1; i >= 0; i--)
        {
            var moved = log.MovedItems[i];
            var current = FindInCustomFences(settings, moved.ItemId);
            var home = settings.Fences.FirstOrDefault(f => f.Id == moved.FromFenceId && f.Kind == FenceKind.Custom);
            if (current == null || home == null)
            {
                notes.Add(current == null ? "有 1 项已被删除，无需移回" : "有 1 项的原围栏已不存在，保留在当前位置");
                continue;
            }

            // 用户之后又手动挪过这个条目：以用户的调整为准，不再移回
            string? currentGroupId = current.Value.Location.AncestorChain.Count > 0 ? current.Value.Location.AncestorChain[^1].Id : null;
            if (current.Value.Fence.Id != moved.ToFenceId || currentGroupId != moved.ToGroupId)
            {
                notes.Add($"「{current.Value.Item.DisplayName}」之后被你挪过位置，保留在当前位置");
                continue;
            }

            List<FenceItem> homeList = home.Items;
            if (moved.FromGroupId != null)
            {
                var group = FenceItemHelper.FindItemLocation(home.Items, moved.FromGroupId)?.Item;
                if (group is { IsGroup: true })
                    homeList = group.Children ??= [];
                else
                    notes.Add($"「{current.Value.Item.DisplayName}」原来的子组已不存在，移回到围栏根目录");
            }

            current.Value.Location.ParentList.Remove(current.Value.Item);
            homeList.Insert(Math.Min(moved.FromIndex, homeList.Count), current.Value.Item);
            touched.Add(current.Value.Fence.Id);
            touched.Add(home.Id);
            reverted++;
        }

        foreach (var added in log.AddedItems)
        {
            var current = FindInCustomFences(settings, added.ItemId);
            if (current == null) continue;
            current.Value.Location.ParentList.Remove(current.Value.Item);
            touched.Add(current.Value.Fence.Id);
            reverted++;
        }

        for (int i = log.CreatedGroups.Count - 1; i >= 0; i--)
        {
            var current = FindInCustomFences(settings, log.CreatedGroups[i].ItemId);
            if (current == null) continue;
            if (current.Value.Item.Children is { Count: > 0 })
            {
                notes.Add($"子组「{current.Value.Item.DisplayName}」里还有你后来放进去的内容，已保留");
                continue;
            }
            current.Value.Location.ParentList.Remove(current.Value.Item);
            touched.Add(current.Value.Fence.Id);
            reverted++;
        }

        foreach (string fenceId in log.CreatedFenceIds)
        {
            var fence = settings.Fences.FirstOrDefault(f => f.Id == fenceId);
            if (fence == null) continue;
            if (fence.Items.Count > 0)
            {
                notes.Add($"围栏「{fence.Title}」里还有你后来放进去的内容，已保留");
                continue;
            }
            deleteFence(fenceId);
            touched.Remove(fenceId);
            placed.Remove(fenceId);
            styled.Remove(fenceId);
            reverted++;
        }

        return new OrganizeUndoResult(reverted, notes, touched, placed, styled);
    }

    private static bool SameColor(string? a, string? b) =>
        string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>只接受 #RRGGBB；返回大写规范形式，无效时返回 null。</summary>
    internal static string? NormalizeHex(string? hex)
    {
        string h = hex?.Trim() ?? string.Empty;
        if (!h.StartsWith('#')) h = "#" + h;
        if (h.Length != 7) return null;
        for (int i = 1; i < 7; i++)
            if (!Uri.IsHexDigit(h[i])) return null;
        return h.ToUpperInvariant();
    }

    /// <summary>只给底色时自动搭配标题栏色：命中预设用预设的；否则深色底提亮约 10%、浅色底压暗约 6%。</summary>
    public static string DeriveHeaderHex(string tintHex)
    {
        var preset = FencePalette.FindByTintHex(tintHex);
        if (preset != null) return preset.HeaderHex.ToUpperInvariant();
        var c = FencePalette.ParseHexColor(tintHex, System.Windows.Media.Colors.Black);
        bool light = FencePalette.IsLightColor(c);
        byte Mix(byte v) => light ? (byte)Math.Round(v * 0.94) : (byte)Math.Round(v + (255 - v) * 0.10);
        return $"#{Mix(c.R):X2}{Mix(c.G):X2}{Mix(c.B):X2}";
    }

    private static bool SameBounds(FenceData f, RectDto r) =>
        Math.Abs(f.Left - r.Left) < 1 && Math.Abs(f.Top - r.Top) < 1 &&
        Math.Abs(f.Width - r.Width) < 1 && Math.Abs(f.Height - r.Height) < 1;

    private static RectDto ToDto(Rect r) => new() { Left = r.Left, Top = r.Top, Width = r.Width, Height = r.Height };

    private static Rect BoundsOf(FenceData f) => new(f.Left, f.Top, Math.Max(1, f.Width), Math.Max(1, f.Height));

    private static string Normalize(string? op) => (op ?? string.Empty).Trim().ToLowerInvariant();

    private static (FenceData Fence, (FenceItem Item, List<FenceItem> ParentList, List<FenceItem> AncestorChain) Location, FenceItem Item)?
        FindInCustomFences(AppSettings settings, string itemId)
    {
        foreach (var fence in settings.Fences)
        {
            if (fence.Kind != FenceKind.Custom) continue;
            var loc = FenceItemHelper.FindItemLocation(fence.Items, itemId);
            if (loc != null)
                return (fence, loc.Value, loc.Value.Item);
        }
        return null;
    }

    /// <summary>执行目标：一个自定义围栏的根目录，或其中的某个子组。</summary>
    private readonly record struct Target(FenceData Fence, FenceItem? Group)
    {
        public List<FenceItem> List => Group == null ? Fence.Items : (Group.Children ??= []);
        public string Label => Group == null ? $"「{Fence.Title}」" : $"「{Fence.Title} › {Group.DisplayName}」";
    }

    private sealed class RunContext(
        AppSettings settings,
        IReadOnlyList<DesktopEntry> desktop,
        IReadOnlyList<Rect> monitors,
        Func<string, Rect?, FenceData> createFence)
    {
        private readonly Dictionary<string, Target> _keys = new(StringComparer.Ordinal);
        private readonly Dictionary<string, DesktopEntry> _desktopByRef =
            desktop.GroupBy(e => DesktopRef.For(e.FullPath)).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        private readonly HashSet<string> _fencedPaths = CollectFencedPaths(settings);
        private readonly HashSet<string> _movedIds = new(StringComparer.Ordinal);

        public OrganizeUndoLog Log { get; } = new();
        public List<OrganizeCheckDto> Skipped { get; } = [];
        public List<string> Changes { get; } = [];
        public HashSet<string> Touched { get; } = new(StringComparer.Ordinal);
        /// <summary>本次指定了位置的围栏（新建时指定或 place），主程序据此把窗口挪到新位置。</summary>
        public HashSet<string> Placed { get; } = new(StringComparer.Ordinal);
        /// <summary>place 实际挪动的次数（新建时指定位置算作“新建”，不计入）。</summary>
        public int PlaceCount { get; private set; }
        /// <summary>本次改了配色的围栏，主程序据此刷新窗口外观。</summary>
        public HashSet<string> Styled { get; } = new(StringComparer.Ordinal);

        public string? CreateFence(OrganizeOperationInput op)
        {
            if (ValidateKey(op.Key) is { } keyError) return keyError;
            if (ValidateTitle(op.Title, "围栏") is { } titleError) return titleError;
            if (Log.CreatedFenceIds.Count >= MaxNewFences) return $"一次最多新建 {MaxNewFences} 个围栏";

            Rect? bounds = null;
            bool adjusted = false;
            if (op.Left != null || op.Top != null || op.Width != null || op.Height != null)
            {
                if (op.Left == null || op.Top == null)
                    return "指定位置时 left 和 top 都要给出（不指定位置则自动排开）";
                if (InvalidSize(op) is { } sizeError) return sizeError;
                var requested = new Rect(op.Left.Value, op.Top.Value, op.Width ?? DefaultFenceWidth, op.Height ?? DefaultFenceHeight);
                var fitted = FitToMonitors(requested, monitors);
                adjusted = !Close(requested, fitted);
                bounds = fitted;
            }

            var fence = createFence(op.Title!.Trim(), bounds);
            _keys[op.Key!.Trim()] = new Target(fence, null);
            Log.CreatedFenceIds.Add(fence.Id);
            Touched.Add(fence.Id);
            if (bounds != null) Placed.Add(fence.Id);
            Changes.Add(bounds is { } b
                ? $"＋ 新建围栏「{fence.Title}」于 {Describe(b)}{(adjusted ? "（已收进屏幕内）" : "")}"
                : $"＋ 新建围栏「{fence.Title}」");
            return null;
        }

        public string? Place(OrganizeOperationInput op)
        {
            string r = (op.Fence ?? op.To)?.Trim() ?? string.Empty;
            if (r.Length == 0) return "缺少要摆放的围栏（fence）";
            FenceData? fence = _keys.TryGetValue(r, out var keyed)
                ? (keyed.Group == null ? keyed.Fence : null)
                : settings.Fences.FirstOrDefault(f => f.Id == r);
            if (fence == null) return $"找不到围栏 {r}（应为本计划 create_fence 的 key 或已有围栏 ID；子组不能单独摆放）";
            if (op.Left == null && op.Top == null && op.Width == null && op.Height == null)
                return "place 至少要给出 left / top / width / height 之一";
            if (InvalidSize(op) is { } sizeError) return sizeError;
            bool createdHere = Log.CreatedFenceIds.Contains(fence.Id);
            if (!createdHere && (fence.IsLocked || settings.LockAllFences))
                return $"围栏「{fence.Title}」已锁定，不能移动";
            if (fence.DockEdge != FenceDockEdge.None)
                return $"围栏「{fence.Title}」贴边收起中，不能移动";
            if (Placed.Contains(fence.Id) && !createdHere)
                return $"围栏「{fence.Title}」在计划里被摆放了多次";

            var from = BoundsOf(fence);
            var requested = new Rect(op.Left ?? fence.Left, op.Top ?? fence.Top, op.Width ?? fence.Width, op.Height ?? fence.Height);
            var fitted = FitToMonitors(requested, monitors);
            // 没要求改的值只是被取整时保持原值（例如 326.4 不要变成 326）
            fitted = new Rect(
                Keep(op.Left, from.Left, fitted.Left),
                Keep(op.Top, from.Top, fitted.Top),
                Keep(op.Width, from.Width, fitted.Width),
                Keep(op.Height, from.Height, fitted.Height));
            if (Close(from, fitted))
                return null; // 已在目标位置：无需改动，也不算失败

            fence.Left = fitted.Left;
            fence.Top = fitted.Top;
            fence.Width = fitted.Width;
            fence.Height = fitted.Height;
            if (!createdHere)
                Log.PlacedFences.Add(new OrganizePlacedFence { FenceId = fence.Id, From = ToDto(from), To = ToDto(fitted) });
            Placed.Add(fence.Id);
            PlaceCount++;
            Touched.Add(fence.Id);
            Changes.Add($"↔ 围栏「{fence.Title}」移到 {Describe(fitted)}{(Close(requested, fitted) ? "" : "（已收进屏幕内）")}");
            return null;
        }

        public string? Style(OrganizeOperationInput op)
        {
            string r = (op.Fence ?? op.To)?.Trim() ?? string.Empty;
            if (r.Length == 0) return "缺少要改配色的围栏（fence）";
            FenceData? fence = _keys.TryGetValue(r, out var keyed)
                ? (keyed.Group == null ? keyed.Fence : null)
                : settings.Fences.FirstOrDefault(f => f.Id == r);
            if (fence == null) return $"找不到围栏 {r}（应为本计划 create_fence 的 key 或已有围栏 ID）";
            if (Styled.Contains(fence.Id)) return $"围栏「{fence.Title}」在计划里被改了多次配色";
            if (op.Preset == null && op.TintColor == null && op.HeaderColor == null && op.Opacity == null)
                return "style 至少要给出 preset / tintColor / headerColor / opacity 之一";

            string? tint = null, header = null, presetName = null;
            if (!string.IsNullOrWhiteSpace(op.Preset))
            {
                string key = op.Preset.Trim();
                var preset = FencePalette.Presets.FirstOrDefault(p =>
                    string.Equals(p.Id, key, StringComparison.OrdinalIgnoreCase) || string.Equals(p.Name, key, StringComparison.Ordinal));
                if (preset == null)
                    return $"没有名为 {key} 的配色预设（可用：{string.Join("、", FencePalette.Presets.Select(p => p.Id))}）";
                tint = preset.TintHex.ToUpperInvariant();
                header = preset.HeaderHex.ToUpperInvariant();
                presetName = preset.Name;
            }
            if (op.TintColor != null)
            {
                tint = NormalizeHex(op.TintColor);
                if (tint == null) return $"tintColor 应为 #RRGGBB 格式，收到 {op.TintColor}";
                header = null;
                presetName = null;
            }
            if (op.HeaderColor != null)
            {
                header = NormalizeHex(op.HeaderColor);
                if (header == null) return $"headerColor 应为 #RRGGBB 格式，收到 {op.HeaderColor}";
            }
            if (op.Opacity is { } o && (double.IsNaN(o) || o < FencePalette.MinOpacity || o > FencePalette.MaxOpacity))
                return "opacity 应为 0.10–1.00 之间的小数（1.00 为完全不透明，如 0.68）";

            string newTint = tint ?? fence.TintColor;
            string newHeader = header ?? (tint != null ? DeriveHeaderHex(tint) : fence.HeaderColor);
            double newOpacity = op.Opacity is { } value ? Math.Round(value, 2) : fence.BackgroundOpacity;
            bool clockWasPureBlack = fence.Kind == FenceKind.Clock && fence.ClockPureBlackCard;
            if (!clockWasPureBlack && SameColor(newTint, fence.TintColor) && SameColor(newHeader, fence.HeaderColor) &&
                Math.Abs(newOpacity - fence.BackgroundOpacity) < 0.005)
                return null; // 已是目标配色：无需改动，也不算失败

            if (!Log.CreatedFenceIds.Contains(fence.Id))
            {
                Log.StyledFences.Add(new OrganizeStyledFence
                {
                    FenceId = fence.Id,
                    FromTint = fence.TintColor,
                    FromHeader = fence.HeaderColor,
                    FromOpacity = fence.BackgroundOpacity,
                    FromClockPureBlack = clockWasPureBlack,
                    ToTint = newTint,
                    ToHeader = newHeader,
                    ToOpacity = newOpacity
                });
            }
            fence.TintColor = newTint;
            fence.HeaderColor = newHeader;
            fence.BackgroundOpacity = newOpacity;
            if (fence.Kind == FenceKind.Clock)
                fence.ClockPureBlackCard = false; // 纯黑卡片模式下配色不生效
            Styled.Add(fence.Id);
            Touched.Add(fence.Id);
            string colorText = presetName != null ? $"{presetName}（{newTint}）" : newTint;
            Changes.Add($"◐ 围栏「{fence.Title}」配色改为 {colorText}，标题栏 {newHeader}，不透明度 {newOpacity * 100:0}%");
            return null;
        }

        /// <summary>指定了位置的围栏与其他围栏明显重叠时给出提醒（不阻止执行）。</summary>
        public IEnumerable<string> FindOverlaps()
        {
            var seen = new HashSet<(string, string)>();
            int count = 0;
            foreach (string id in Placed)
            {
                var a = settings.Fences.FirstOrDefault(f => f.Id == id);
                if (a == null) continue;
                foreach (var b in settings.Fences)
                {
                    if (b.Id == a.Id || b.DockEdge != FenceDockEdge.None) continue;
                    var key = string.CompareOrdinal(a.Id, b.Id) < 0 ? (a.Id, b.Id) : (b.Id, a.Id);
                    if (!seen.Add(key)) continue;
                    var inter = Rect.Intersect(BoundsOf(a), BoundsOf(b));
                    if (inter.IsEmpty || inter.Width < 24 || inter.Height < 24) continue;
                    if (++count > MaxOverlapNotes) yield break;
                    yield return $"围栏「{a.Title}」会和「{b.Title}」重叠";
                }
            }
        }

        private static string? InvalidSize(OrganizeOperationInput op)
        {
            if (op.Width is <= 0 || op.Height is <= 0) return "width / height 必须大于 0";
            foreach (double? v in new[] { op.Left, op.Top, op.Width, op.Height })
                if (v is { } d && (double.IsNaN(d) || double.IsInfinity(d) || Math.Abs(d) > 100000)) return "位置或尺寸数值无效";
            return null;
        }

        private static double Keep(double? requested, double original, double fitted) =>
            requested == null && Math.Abs(original - fitted) < 1 ? original : fitted;

        private static bool Close(Rect a, Rect b) =>
            Math.Abs(a.Left - b.Left) < 1 && Math.Abs(a.Top - b.Top) < 1 &&
            Math.Abs(a.Width - b.Width) < 1 && Math.Abs(a.Height - b.Height) < 1;

        private string Describe(Rect r)
        {
            int screen = 0;
            var center = new Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
            for (int i = 0; i < monitors.Count; i++)
                if (monitors[i].Contains(center)) { screen = i + 1; break; }
            string where = monitors.Count > 1 && screen > 0 ? $"第 {screen} 块屏 " : "";
            return $"{where}({r.Left:0}, {r.Top:0})，{r.Width:0}×{r.Height:0}";
        }

        public string? CreateGroup(OrganizeOperationInput op)
        {
            if (ValidateKey(op.Key) is { } keyError) return keyError;
            if (ValidateTitle(op.Title, "子组") is { } titleError) return titleError;
            if (Resolve(op.In ?? op.To, out var target) is { } targetError) return targetError;
            if (target.Group is { HasCanvasBounds: true }) return "自由画布子围栏里不能再建子组";
            if (DepthOf(target) + 1 > FenceItemHelper.MaxGroupDepth)
                return $"子组最多嵌套 {FenceItemHelper.MaxGroupDepth} 层";

            var group = FenceItemHelper.CreateGroup(target.List, op.Title!.Trim());
            _keys[op.Key!.Trim()] = new Target(target.Fence, group);
            Log.CreatedGroups.Add(new OrganizeItemRef { FenceId = target.Fence.Id, ItemId = group.Id });
            Touched.Add(target.Fence.Id);
            Changes.Add($"＋ 在{target.Label}里新建子组「{group.DisplayName}」");
            return null;
        }

        public string? Add(OrganizeOperationInput op)
        {
            string itemRef = op.Item?.Trim() ?? string.Empty;
            if (!itemRef.StartsWith(DesktopRef.Prefix, StringComparison.Ordinal))
                return "add 只能收纳桌面条目（d: 开头的 ref）；围栏里已有的条目请用 move";
            if (!_desktopByRef.TryGetValue(itemRef, out var entry))
                return $"桌面上找不到 {itemRef}（可能已被删除或改名）";
            if (_fencedPaths.Contains(NormalizePath(entry.FullPath)))
                return $"「{entry.Name}」已经在某个围栏里了";
            if (Resolve(op.To, out var target) is { } targetError) return targetError;

            var item = new FenceItem
            {
                DisplayName = entry.Name,
                TargetPath = entry.FullPath,
                IsDirectory = entry.IsDirectory
            };
            target.List.Add(item);
            _fencedPaths.Add(NormalizePath(entry.FullPath));
            Log.AddedItems.Add(new OrganizeItemRef { FenceId = target.Fence.Id, ItemId = item.Id });
            Touched.Add(target.Fence.Id);
            Changes.Add($"  收纳「{entry.Name}」→ {target.Label}");
            return null;
        }

        public string? Move(OrganizeOperationInput op)
        {
            string itemId = op.Item?.Trim() ?? string.Empty;
            if (itemId.StartsWith(DesktopRef.Prefix, StringComparison.Ordinal))
                return "桌面条目请用 add 收纳，move 只移动围栏里已有的条目";
            if (!_movedIds.Add(itemId))
                return "同一条目在计划里被移动了多次";
            var source = FindInCustomFences(settings, itemId);
            if (source == null)
                return $"自定义围栏里找不到条目 {itemId}";
            if (Resolve(op.To, out var target) is { } targetError) return targetError;

            var (fromFence, location, item) = source.Value;
            if (ReferenceEquals(location.ParentList, target.List))
                return null; // 已在目标位置：无需改动，也不算失败

            if (item.IsGroup)
            {
                if (target.Group != null &&
                    (ReferenceEquals(target.Group, item) ||
                     FenceItemHelper.FindItemLocation(item.Children ?? [], target.Group.Id) != null))
                    return "不能把子组移进它自己或它的下级子组";
                if (TargetChain(target).Any(g => g.HasCanvasBounds))
                    return "子组不能移进自由画布子围栏";
                if (DepthOf(target) + FenceItemHelper.GetSubtreeGroupDepth(item) > FenceItemHelper.MaxGroupDepth)
                    return $"移动后子组会超过 {FenceItemHelper.MaxGroupDepth} 层嵌套上限";
            }

            Log.MovedItems.Add(new OrganizeMovedItem
            {
                ItemId = item.Id,
                FromFenceId = fromFence.Id,
                FromGroupId = location.AncestorChain.Count > 0 ? location.AncestorChain[^1].Id : null,
                FromIndex = location.ParentList.IndexOf(item),
                ToFenceId = target.Fence.Id,
                ToGroupId = target.Group?.Id
            });
            location.ParentList.Remove(item);
            target.List.Add(item);
            Touched.Add(fromFence.Id);
            Touched.Add(target.Fence.Id);
            Changes.Add($"  移动「{item.DisplayName}」→ {target.Label}");
            return null;
        }

        public string? CreateRule(OrganizeOperationInput op)
        {
            if (ValidateTitle(op.Title, "规则") is { } titleError) return titleError;
            string extensions = op.Extensions?.Trim() ?? string.Empty;
            string nameContains = op.NameContains?.Trim() ?? string.Empty;
            if (extensions.Length == 0 && nameContains.Length == 0)
                return "规则至少要有 extensions 或 nameContains 之一";
            if (Resolve(op.To, out var target) is { } targetError) return targetError;
            if (target.Group != null) return "规则只能指向围栏，不能指向子组";
            if (Log.CreatedRuleIds.Count >= MaxNewRules) return $"一次最多新建 {MaxNewRules} 条规则";

            var rule = new AutoRule
            {
                Name = op.Title!.Trim(),
                Extensions = extensions,
                NameContains = nameContains,
                TargetFenceId = target.Fence.Id,
                IsEnabled = true
            };
            settings.Rules.Add(rule);
            Log.CreatedRuleIds.Add(rule.Id);
            string condition = string.Join(" / ", new[] { extensions, nameContains.Length > 0 ? $"名称含“{nameContains}”" : "" }.Where(s => s.Length > 0));
            Changes.Add($"＋ 新建规则「{rule.Name}」：{condition} → {target.Label}");
            return null;
        }

        private string? ValidateKey(string? key)
        {
            if (string.IsNullOrWhiteSpace(key)) return "缺少 key（供后续操作引用）";
            return _keys.ContainsKey(key.Trim()) ? $"key「{key.Trim()}」重复" : null;
        }

        private static string? ValidateTitle(string? title, string what)
        {
            if (string.IsNullOrWhiteSpace(title)) return $"缺少{what}标题";
            return title.Trim().Length > MaxTitleLength ? $"{what}标题不能超过 {MaxTitleLength} 个字" : null;
        }

        /// <summary>解析 to / in：本计划的 key → 已有自定义围栏 ID → 已有子组 ref。</summary>
        private string? Resolve(string? reference, out Target target)
        {
            target = default;
            string r = reference?.Trim() ?? string.Empty;
            if (r.Length == 0) return "缺少目标（to）";
            if (_keys.TryGetValue(r, out target)) return null;

            var fence = settings.Fences.FirstOrDefault(f => f.Id == r);
            if (fence != null)
            {
                if (fence.Kind != FenceKind.Custom)
                {
                    string kind = fence.Kind switch
                    {
                        FenceKind.Memo => "备忘录围栏",
                        FenceKind.Clock => "时钟围栏",
                        FenceKind.FolderPortal => "文件夹传送门",
                        FenceKind.Agenda => "日程围栏",
                        _ => fence.Kind.ToString()
                    };
                    return $"目标「{fence.Title}」是{kind}，只能放进自定义围栏";
                }
                target = new Target(fence, null);
                return null;
            }

            var found = FindInCustomFences(settings, r);
            if (found is { Item.IsGroup: true })
            {
                target = new Target(found.Value.Fence, found.Value.Item);
                return null;
            }
            return $"找不到目标 {r}（应为本计划的 key、自定义围栏 ID 或子组 ref）";
        }

        private List<FenceItem> TargetChain(Target target)
        {
            if (target.Group == null) return [];
            var loc = FenceItemHelper.FindItemLocation(target.Fence.Items, target.Group.Id);
            return loc == null ? [target.Group] : [.. loc.Value.AncestorChain, target.Group];
        }

        /// <summary>目标所在的子组层级：围栏根目录为 0，第一层子组为 1。</summary>
        private int DepthOf(Target target) => TargetChain(target).Count;

        private static HashSet<string> CollectFencedPaths(AppSettings s)
        {
            var set = new HashSet<string>(
                s.Fences.Where(f => f.Kind == FenceKind.Custom)
                    .SelectMany(f => FenceItemHelper.EnumerateAllEntries(f.Items))
                    .Select(i => NormalizePath(i.TargetPath))
                    .Where(p => p.Length > 0),
                StringComparer.OrdinalIgnoreCase);
            foreach (var portal in s.Fences.Where(f => f.Kind == FenceKind.FolderPortal))
            {
                string p = NormalizePath(portal.PortalPath);
                if (p.Length > 0) set.Add(p);
            }
            return set;
        }
    }

    internal static string NormalizePath(string? path) =>
        string.IsNullOrWhiteSpace(path) ? string.Empty : path.Trim().TrimEnd('\\', '/');
}
