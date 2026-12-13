using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using DeskCorral.Models;
using DeskCorral.Native;
using DeskCorral.Views;

namespace DeskCorral.Services;

/// <summary>
/// AI 助手（MCP）整理围栏：计划预览 → 主程序内由用户确认 → 执行并记录逆操作 → 可撤销；以及整理偏好说明。
/// 只改围栏结构与自动归类规则，绝不触碰磁盘上的用户文件。
/// </summary>
public sealed partial class FenceManager
{
    private static readonly TimeSpan OrganizePlanTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan OrganizeConfirmTimeout = TimeSpan.FromSeconds(45);
    private const int MaxPendingOrganizePlans = 20;
    private const int MaxOrganizeUndoLogs = 5;

    private readonly Dictionary<string, (OrganizePlanInput Plan, DateTime ExpiresUtc)> _organizePlans = new(StringComparer.Ordinal);
    private bool _organizeConfirmOpen;

    private string OrganizeUndoDirectory => Path.Combine(_storage.ConfigDirectory, "undo");

    /// <summary>在 UI 线程执行 organize.* 请求（desktop 为调用方在后台线程预先扫描的桌面清单）。</summary>
    private IpcCommandResponse ExecuteOrganizeCommand(IpcCommandRequest request, IReadOnlyList<DesktopEntry>? desktop)
    {
        if (!Settings.AllowAiOrganize)
            return Fail("AI 整理已在 DeskCorral 设置中关闭（设置 › 通用与备份 › AI 助手）");
        if (_organizeConfirmOpen)
            return Fail("已有一个整理确认框在等待用户处理，请稍后再试");

        string op = (request.Op ?? string.Empty).Trim().ToLowerInvariant();
        return op switch
        {
            OrganizePlanService.OpPlan => PlanOrganize(request, desktop ?? SystemDesktopInventory.Shared.Scan()),
            OrganizePlanService.OpApply => ApplyOrganize(request, desktop ?? SystemDesktopInventory.Shared.Scan()),
            OrganizePlanService.OpUndo => UndoOrganize(request),
            OrganizePlanService.OpSetPreferences => SetOrganizePreferences(request),
            _ => Fail($"不支持的操作：{request.Op}")
        };
    }

    private IpcCommandResponse PlanOrganize(IpcCommandRequest request, IReadOnlyList<DesktopEntry> desktop)
    {
        if (OrganizePlanService.ValidateShape(request.Plan) is { } shapeError)
            return Fail(shapeError);

        var report = OrganizePlanService.Preview(Settings, request.Plan!, desktop, GetOrganizeWorkAreas());
        if (!OrganizePlanService.HasEffect(report))
            return new IpcCommandResponse { Ok = false, Error = "计划里没有可执行的操作，详见 skippedOperations", Organize = report };

        PruneOrganizePlans();
        string planId = Guid.NewGuid().ToString("N")[..12];
        _organizePlans[planId] = (request.Plan!, DateTime.UtcNow + OrganizePlanTtl);
        report.PlanId = planId;
        return new IpcCommandResponse
        {
            Ok = true,
            Message = $"预览：{OrganizePlanService.DescribeCounts(report)}。计划 10 分钟内有效，调用 desktop_apply_plan 后会请用户在 DeskCorral 里确认。",
            Organize = report
        };
    }

    private IpcCommandResponse ApplyOrganize(IpcCommandRequest request, IReadOnlyList<DesktopEntry> desktop)
    {
        PruneOrganizePlans();
        string planId = request.PlanId?.Trim() ?? string.Empty;
        if (!_organizePlans.TryGetValue(planId, out var pending))
            return Fail("计划不存在或已过期（有效期 10 分钟），请重新调用 desktop_plan_organize");

        // 用当前状态重新预览，确认框里展示的就是马上要发生的变更
        var workAreas = GetOrganizeWorkAreas();
        var preview = OrganizePlanService.Preview(Settings, pending.Plan, desktop, workAreas);
        if (!OrganizePlanService.HasEffect(preview))
        {
            _organizePlans.Remove(planId);
            return new IpcCommandResponse { Ok = false, Error = "桌面或围栏已经变化，计划里已没有可执行的操作", Organize = preview };
        }

        if (!AskOrganizeConfirm("AI 想整理你的围栏", BuildConfirmMessage(preview), "应用"))
            return Fail("用户取消了本次整理（或 45 秒内没有确认）");

        _organizePlans.Remove(planId);
        var result = OrganizePlanService.Run(Settings, pending.Plan, desktop, workAreas,
            (title, bounds) => CreateCustomFence(title, bounds));
        RefreshOrganizedFences(result.TouchedFenceIds);
        ApplyOrganizedBounds(result.PlacedFenceIds);
        ApplyOrganizedStyles(result.StyledFenceIds);
        SaveLayout();

        if (OrganizePlanService.HasEffect(result.Report))
        {
            SaveOrganizeUndoLog(result.UndoLog);
            result.Report.UndoId = result.UndoLog.Id;
        }

        return new IpcCommandResponse
        {
            Ok = true,
            Message = $"已执行：{OrganizePlanService.DescribeCounts(result.Report)}。可用 desktop_undo_organize 撤销。",
            Organize = result.Report
        };
    }

    private IpcCommandResponse UndoOrganize(IpcCommandRequest request)
    {
        var (log, path) = LoadOrganizeUndoLog(request.UndoId);
        if (log == null || path == null)
            return Fail(string.IsNullOrWhiteSpace(request.UndoId) ? "没有可以撤销的 AI 整理" : $"找不到整理记录 {request.UndoId}（只保留最近 {MaxOrganizeUndoLogs} 次）");

        string when = log.CreatedAtUtc.ToLocalTime().ToString("MM-dd HH:mm");
        string message =
            $"撤销 {when} 的整理「{log.Summary}」：\n" +
            $"移除收纳进来的 {log.AddedItems.Count} 项、移回 {log.MovedItems.Count} 项、删除 {log.CreatedRuleIds.Count} 条新规则、" +
            $"把 {log.PlacedFences.Count} 个围栏放回原位、恢复 {log.StyledFences.Count} 个围栏的配色，" +
            $"并删除已经空了的新围栏（{log.CreatedFenceIds.Count} 个）和新子组（{log.CreatedGroups.Count} 个）。\n\n只改围栏，不会动任何文件。";
        if (!AskOrganizeConfirm("撤销 AI 整理", message, "撤销"))
            return Fail("用户取消了撤销（或 45 秒内没有确认）");

        var result = OrganizePlanService.Undo(Settings, log, DeleteFence);
        RefreshOrganizedFences(result.TouchedFenceIds);
        ApplyOrganizedBounds(result.PlacedFenceIds);
        ApplyOrganizedStyles(result.StyledFenceIds);
        SaveLayout();
        TryDeleteFile(path);

        return new IpcCommandResponse
        {
            Ok = true,
            Message = result.Notes.Count > 0
                ? $"已撤销 {result.RevertedCount} 项变更。{string.Join("；", result.Notes)}"
                : $"已撤销 {result.RevertedCount} 项变更",
            AffectedCount = result.RevertedCount
        };
    }

    private IpcCommandResponse SetOrganizePreferences(IpcCommandRequest request)
    {
        string text = (request.Text ?? string.Empty).Trim();
        if (text.Length > OrganizePlanService.MaxPreferencesLength)
            return Fail($"偏好说明最多 {OrganizePlanService.MaxPreferencesLength} 字，当前 {text.Length} 字，请精简后再保存");

        string preview = text.Length == 0 ? "（清空偏好说明）" : text.Length > 600 ? text[..600] + "…" : text;
        if (!AskOrganizeConfirm("AI 想更新你的整理偏好", $"保存为以下内容（会替换原有的偏好说明）：\n\n{preview}", "保存"))
            return Fail("用户取消了保存（或 45 秒内没有确认）");

        Settings.AiOrganizePreferences = text;
        SaveLayout();
        return new IpcCommandResponse { Ok = true, Message = "整理偏好已保存", Preferences = text };
    }

    private bool AskOrganizeConfirm(string title, string message, string confirmText)
    {
        if (!Settings.AiOrganizeRequireConfirm)
            return true;

        _organizeConfirmOpen = true;
        try
        {
            return ConfirmDialog.Confirm(message, title, owner: null, confirmText: confirmText, cancelText: "取消",
                autoCancelAfter: OrganizeConfirmTimeout);
        }
        finally
        {
            _organizeConfirmOpen = false;
        }
    }

    private static string BuildConfirmMessage(OrganizeReportDto preview)
    {
        var sb = new StringBuilder();
        sb.AppendLine(preview.Summary);
        sb.AppendLine(OrganizePlanService.DescribeCounts(preview));
        sb.AppendLine();
        var changes = preview.Changes ?? [];
        foreach (string line in changes.Take(14))
            sb.AppendLine(line);
        if (changes.Count > 14 || preview.Notes?.Count > 0)
            sb.AppendLine("……其余变更见上方统计");
        sb.AppendLine();
        sb.Append("只调整围栏与规则，不会移动、改名或删除任何文件；执行后可让 AI 撤销。");
        return sb.ToString();
    }

    private void RefreshOrganizedFences(IEnumerable<string> fenceIds)
    {
        foreach (string id in fenceIds)
        {
            if (_windows.TryGetValue(id, out var win))
                win.RefreshItems();
        }
    }

    /// <summary>与 display_list 相同的屏幕顺序（主屏为第 1 块），确认框里的“第 N 块屏”才对得上。</summary>
    private static List<Rect> GetOrganizeWorkAreas()
    {
        var displays = DisplayEnumerator.GetDisplays();
        return displays.Count > 0 ? displays.Select(d => d.WorkArea).ToList() : Win32Interop.GetAllMonitorWorkAreasDip();
    }

    private void ApplyOrganizedBounds(IEnumerable<string> fenceIds)
    {
        foreach (string id in fenceIds)
        {
            if (_windows.TryGetValue(id, out var win))
                win.ApplySnapshotBounds(new Rect(win.Data.Left, win.Data.Top, win.Data.Width, win.Data.Height), win.Data.IsRolledUp);
        }
    }

    private void ApplyOrganizedStyles(IEnumerable<string> fenceIds)
    {
        foreach (string id in fenceIds)
        {
            if (_windows.TryGetValue(id, out var win))
                win.ApplyVisualStyle(animate: true);
        }
    }

    private void PruneOrganizePlans()
    {
        var now = DateTime.UtcNow;
        foreach (string expired in _organizePlans.Where(p => p.Value.ExpiresUtc <= now).Select(p => p.Key).ToList())
            _organizePlans.Remove(expired);
        while (_organizePlans.Count >= MaxPendingOrganizePlans)
            _organizePlans.Remove(_organizePlans.MinBy(p => p.Value.ExpiresUtc).Key);
    }

    private void SaveOrganizeUndoLog(OrganizeUndoLog log)
    {
        try
        {
            Directory.CreateDirectory(OrganizeUndoDirectory);
            string path = Path.Combine(OrganizeUndoDirectory, $"organize-{log.CreatedAtUtc:yyyyMMdd-HHmmss}-{log.Id}.json");
            File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(log, IpcJsonContext.Default.OrganizeUndoLog));

            // 只保留最近几次（这些是 DeskCorral 自己的记录文件，不是用户文件）
            foreach (var old in new DirectoryInfo(OrganizeUndoDirectory).GetFiles("organize-*.json")
                         .OrderByDescending(f => f.Name, StringComparer.Ordinal)
                         .Skip(MaxOrganizeUndoLogs))
            {
                TryDeleteFile(old.FullName);
            }
        }
        catch
        {
            // 写不了撤销记录不影响本次整理本身
        }
    }

    private (OrganizeUndoLog? Log, string? Path) LoadOrganizeUndoLog(string? undoId)
    {
        if (!Directory.Exists(OrganizeUndoDirectory))
            return (null, null);

        var files = new DirectoryInfo(OrganizeUndoDirectory).GetFiles("organize-*.json")
            .OrderByDescending(f => f.Name, StringComparer.Ordinal);
        foreach (var file in files)
        {
            string id = undoId?.Trim() ?? string.Empty;
            if (id.Length > 0 && !file.Name.EndsWith($"-{id}.json", StringComparison.Ordinal))
                continue;
            try
            {
                var log = JsonSerializer.Deserialize(File.ReadAllBytes(file.FullName), IpcJsonContext.Default.OrganizeUndoLog);
                if (log != null)
                    return (log, file.FullName);
            }
            catch
            {
                // 损坏的记录跳过
            }
        }
        return (null, null);
    }

    private static void TryDeleteFile(string path)
    {
        try { File.Delete(path); } catch { /* ignore */ }
    }

    private static IpcCommandResponse Fail(string error) => new() { Ok = false, Error = error };
}
