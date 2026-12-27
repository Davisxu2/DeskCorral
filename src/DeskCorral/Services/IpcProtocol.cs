using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeskCorral.Services;

public sealed class TodoBatchInputItem
{
    public string Text { get; set; } = string.Empty;
    public string? Priority { get; set; }
    public string? DueDate { get; set; }
    public string? ReminderAt { get; set; }
    public bool? IsPinned { get; set; }
}

public sealed class IpcCommandRequest
{
    public string Op { get; set; } = string.Empty;
    public string? Fence { get; set; }
    public string? Id { get; set; }
    public string? Text { get; set; }
    public string? Status { get; set; }
    public string? Priority { get; set; }
    public string? DueDate { get; set; }
    public string? ReminderAt { get; set; }
    public bool? IsPinned { get; set; }
    public bool? Completed { get; set; }
    public bool? OverdueOnly { get; set; }
    public List<TodoBatchInputItem>? Items { get; set; }

    /// <summary>fence.listAll：是否展开自定义围栏的条目树</summary>
    public bool? IncludeItems { get; set; }

    /// <summary>desktop.listUnorganized：分页游标（上一页返回的 nextCursor）</summary>
    public string? Cursor { get; set; }

    /// <summary>desktop.listUnorganized：单页条数</summary>
    public int? Limit { get; set; }

    /// <summary>organize.plan：AI 提交的整理计划</summary>
    public OrganizePlanInput? Plan { get; set; }

    /// <summary>organize.apply：要执行的计划 ID</summary>
    public string? PlanId { get; set; }

    /// <summary>organize.undo：要撤销的整理 ID（留空为最近一次）</summary>
    public string? UndoId { get; set; }
}

/// <summary>
/// AI 整理计划中的一条操作。op：create_fence / create_group / add / move / create_rule。
/// </summary>
public sealed class OrganizeOperationInput
{
    public string? Op { get; set; }
    /// <summary>本计划内的引用名（create_fence / create_group 用，供后续操作的 to / in 引用）</summary>
    public string? Key { get; set; }
    /// <summary>围栏 / 子组标题，或规则名称</summary>
    public string? Title { get; set; }
    /// <summary>add：桌面条目 ref（d:xxxx）；move：围栏内条目 ref（FenceItem.Id）</summary>
    public string? Item { get; set; }
    /// <summary>目标：本计划的 key、已有自定义围栏 ID 或已有子组 ref</summary>
    public string? To { get; set; }
    /// <summary>create_group 的所在位置（同 to）</summary>
    public string? In { get; set; }
    /// <summary>create_rule：扩展名列表，如 ".png,.jpg"</summary>
    public string? Extensions { get; set; }
    /// <summary>create_rule：文件名关键词</summary>
    public string? NameContains { get; set; }
    /// <summary>place：要摆放的围栏（本计划的 key 或任意已有围栏 ID）</summary>
    public string? Fence { get; set; }
    /// <summary>create_fence / place：位置与尺寸（DIP，与 fence_list / display_list 同一坐标系）</summary>
    public double? Left { get; set; }
    public double? Top { get; set; }
    public double? Width { get; set; }
    public double? Height { get; set; }
    /// <summary>style：配色预设 ID 或名称（如 deep-ocean / 深海蓝）</summary>
    public string? Preset { get; set; }
    /// <summary>style：底色 #RRGGBB</summary>
    public string? TintColor { get; set; }
    /// <summary>style：标题栏颜色 #RRGGBB（不给时按底色自动搭配）</summary>
    public string? HeaderColor { get; set; }
    /// <summary>style：背景不透明度 0.10–1.00</summary>
    public double? Opacity { get; set; }
}

public sealed class OrganizePlanInput
{
    public string? Summary { get; set; }
    public List<OrganizeOperationInput>? Operations { get; set; }
}

public sealed class OrganizeCheckDto
{
    public int Index { get; set; }
    public string? Op { get; set; }
    public string Reason { get; set; } = string.Empty;
}

/// <summary>
/// 整理计划预览 / 执行结果（预览时有 planId，执行后有 undoId）。
/// </summary>
public sealed class OrganizeReportDto
{
    public string? PlanId { get; set; }
    public string? UndoId { get; set; }
    public string Summary { get; set; } = string.Empty;
    public int CreatedFences { get; set; }
    public int CreatedGroups { get; set; }
    public int AddedItems { get; set; }
    public int MovedItems { get; set; }
    public int CreatedRules { get; set; }
    public int PlacedFences { get; set; }
    public int StyledFences { get; set; }
    public int Skipped { get; set; }
    public List<OrganizeCheckDto>? SkippedOperations { get; set; }
    public List<string>? Changes { get; set; }
    public List<string>? Notes { get; set; }
}

public sealed class OrganizeItemRef
{
    public string FenceId { get; set; } = string.Empty;
    public string ItemId { get; set; } = string.Empty;
}

public sealed class OrganizeMovedItem
{
    public string ItemId { get; set; } = string.Empty;
    public string FromFenceId { get; set; } = string.Empty;
    public string? FromGroupId { get; set; }
    public int FromIndex { get; set; }
    public string ToFenceId { get; set; } = string.Empty;
    public string? ToGroupId { get; set; }
}

public sealed class OrganizeStyledFence
{
    public string FenceId { get; set; } = string.Empty;
    public string FromTint { get; set; } = string.Empty;
    public string FromHeader { get; set; } = string.Empty;
    public double FromOpacity { get; set; }
    public bool FromClockPureBlack { get; set; }
    public string ToTint { get; set; } = string.Empty;
    public string ToHeader { get; set; } = string.Empty;
    public double ToOpacity { get; set; }
}

public sealed class OrganizePlacedFence
{
    public string FenceId { get; set; } = string.Empty;
    public RectDto From { get; set; } = new();
    public RectDto To { get; set; } = new();
}

/// <summary>
/// 一次 AI 整理的逆操作日志（落盘到 %AppData%\DeskCorral\undo，重启后仍可撤销）。
/// </summary>
public sealed class OrganizeUndoLog
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public string Summary { get; set; } = string.Empty;
    public List<string> CreatedFenceIds { get; set; } = [];
    public List<OrganizeItemRef> CreatedGroups { get; set; } = [];
    public List<OrganizeItemRef> AddedItems { get; set; } = [];
    public List<OrganizeMovedItem> MovedItems { get; set; } = [];
    public List<string> CreatedRuleIds { get; set; } = [];
    public List<OrganizePlacedFence> PlacedFences { get; set; } = [];
    public List<OrganizeStyledFence> StyledFences { get; set; } = [];
}

/// <summary>
/// 面向 AI 的围栏概览（不含任何本地绝对路径）。
/// </summary>
public sealed class RectDto
{
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
}

public sealed class DisplayFenceDto
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
}

/// <summary>
/// 一块显示器（bounds / workArea 与围栏 left/top/width/height 同一坐标系，单位 DIP）。
/// </summary>
public sealed class DisplayDto
{
    public int Index { get; set; }
    public bool IsPrimary { get; set; }
    public string Resolution { get; set; } = string.Empty;
    public int ScalePercent { get; set; }
    public RectDto Bounds { get; set; } = new();
    public RectDto WorkArea { get; set; } = new();
    public List<DisplayFenceDto> Fences { get; set; } = [];
}

public sealed class FenceInfoDto
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public int? ItemCount { get; set; }
    public int? GroupCount { get; set; }
    public bool IsLocked { get; set; }
    public bool IsRolledUp { get; set; }
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public string? TintColor { get; set; }
    public string? HeaderColor { get; set; }
    public double? Opacity { get; set; }
    public string? PortalFolderName { get; set; }
    public List<FenceItemDto>? Items { get; set; }
}

/// <summary>
/// 自定义围栏内的条目（ref = FenceItem.Id；只暴露显示名与扩展名，不暴露路径或网址）。
/// </summary>
public sealed class FenceItemDto
{
    public string Ref { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Ext { get; set; }
    public bool? IsDir { get; set; }
    public bool? IsUrl { get; set; }
    public bool? IsGroup { get; set; }
    public List<FenceItemDto>? Children { get; set; }
}

/// <summary>
/// 跨围栏检索命中（kind：file / group / fence / memo；不含路径，只有显示名、扩展名与所在位置）。
/// </summary>
public sealed class SearchHitDto
{
    public string Kind { get; set; } = string.Empty;
    public string FenceId { get; set; } = string.Empty;
    public string FenceTitle { get; set; } = string.Empty;
    public string FenceKind { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Ext { get; set; }
    public bool? IsDir { get; set; }
    public List<string>? GroupPath { get; set; }
    public string? MemoItemId { get; set; }
}

public sealed class MemoContentDto
{
    public string FenceId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Mode { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public bool? Truncated { get; set; }
    public int AttachmentCount { get; set; }
    public string? UpdatedAt { get; set; }
}

public sealed class LayoutSnapshotDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
    public int FenceCount { get; set; }
}

public sealed class AutoRuleDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool IsEnabled { get; set; }
    public string? Extensions { get; set; }
    public string? NameContains { get; set; }
    public string TargetFenceId { get; set; } = string.Empty;
    public string? TargetFenceTitle { get; set; }
}

/// <summary>
/// 桌面上尚未被任何自定义围栏收纳的条目（ref 为路径哈希，不暴露路径）。
/// </summary>
public sealed class DesktopEntryDto
{
    public string Ref { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Ext { get; set; }
    public bool IsDir { get; set; }
    public long? SizeBytes { get; set; }
    public string? ModifiedAt { get; set; }
    public string Location { get; set; } = "user";
}

public sealed class MemoFenceSummaryDto
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Mode { get; set; } = string.Empty;
    public int TotalCount { get; set; }
    public int PendingCount { get; set; }
    public int CompletedCount { get; set; }
    public int OverdueCount { get; set; }
}

public sealed class TodoItemDto
{
    public string Id { get; set; } = string.Empty;
    public string FenceId { get; set; } = string.Empty;
    public string FenceTitle { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public bool IsCompleted { get; set; }
    public bool IsPinned { get; set; }
    public string Priority { get; set; } = "None";
    public string? DueDate { get; set; }
    public string? ReminderAt { get; set; }
    public bool IsOverdue { get; set; }
}

public sealed class IpcCommandResponse
{
    public bool Ok { get; set; }
    public string? Message { get; set; }
    public string? Error { get; set; }
    public List<MemoFenceSummaryDto>? Fences { get; set; }
    public List<TodoItemDto>? Todos { get; set; }
    public int? AffectedCount { get; set; }
    public bool? OfflineMode { get; set; }
    public List<FenceInfoDto>? FenceInfos { get; set; }
    public List<DesktopEntryDto>? DesktopEntries { get; set; }
    public int? TotalCount { get; set; }
    public string? NextCursor { get; set; }
    public List<SearchHitDto>? SearchHits { get; set; }
    public MemoContentDto? Memo { get; set; }
    public List<LayoutSnapshotDto>? LayoutSnapshots { get; set; }
    public List<AutoRuleDto>? Rules { get; set; }
    public bool? AutoWatchDesktopForRules { get; set; }
    public OrganizeReportDto? Organize { get; set; }
    public string? Preferences { get; set; }
    public List<DisplayDto>? Displays { get; set; }
}

public sealed class JsonRpcRequest
{
    [JsonPropertyName("jsonrpc")]
    public string? JsonRpc { get; set; }

    [JsonPropertyName("id")]
    public JsonElement? Id { get; set; }

    [JsonPropertyName("method")]
    public string? Method { get; set; }

    [JsonPropertyName("params")]
    public JsonElement? Params { get; set; }
}

public sealed class JsonRpcResponse
{
    [JsonPropertyName("jsonrpc")]
    public string JsonRpc { get; set; } = "2.0";

    [JsonPropertyName("id")]
    public JsonElement? Id { get; set; }

    [JsonPropertyName("result")]
    public object? Result { get; set; }

    [JsonPropertyName("error")]
    public JsonRpcError? Error { get; set; }
}

public sealed class JsonRpcError
{
    [JsonPropertyName("code")]
    public int Code { get; set; }

    [JsonPropertyName("message")]
    public string Message { get; set; } = string.Empty;
}

public sealed class McpServerInfo
{
    public string Name { get; set; } = "deskcorral";
    public string Version { get; set; } = typeof(McpServerInfo).Assembly.GetName().Version!.ToString(3);
}

public sealed class McpToolsCapability
{
    public bool ListChanged { get; set; }
}

public sealed class McpCapabilities
{
    public McpToolsCapability Tools { get; set; } = new();
}

public sealed class McpInitializeResult
{
    public string ProtocolVersion { get; set; } = "2024-11-05";
    public McpCapabilities Capabilities { get; set; } = new();
    public McpServerInfo ServerInfo { get; set; } = new();
}

public sealed class McpSchemaProperty
{
    public string Type { get; set; } = "string";
    public string Description { get; set; } = string.Empty;
    public List<string>? Enum { get; set; }
    public McpInputSchema? Items { get; set; }
}

public sealed class McpInputSchema
{
    public string Type { get; set; } = "object";
    public Dictionary<string, McpSchemaProperty>? Properties { get; set; }
    public List<string>? Required { get; set; }
}

public sealed class McpToolDescriptor
{
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public McpInputSchema InputSchema { get; set; } = new();
}

public sealed class McpToolsListResult
{
    public List<McpToolDescriptor> Tools { get; set; } = [];
}

public sealed class McpToolCallParams
{
    public string? Name { get; set; }
    public JsonElement? Arguments { get; set; }
}

public sealed class McpTextContent
{
    public string Type { get; set; } = "text";
    public string Text { get; set; } = string.Empty;
}

public sealed class McpToolCallResult
{
    public List<McpTextContent> Content { get; set; } = [];
    public bool? IsError { get; set; }
}

/// <summary>
/// 紧凑单行（WriteIndented = false）源生成 JSON 上下文：供 Named Pipe 按行通信与 MCP stdio 协议零反射序列化。
/// </summary>
[JsonSourceGenerationOptions(
    WriteIndented = false,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(IpcCommandRequest))]
[JsonSerializable(typeof(IpcCommandResponse))]
[JsonSerializable(typeof(TodoBatchInputItem))]
[JsonSerializable(typeof(List<TodoBatchInputItem>))]
[JsonSerializable(typeof(MemoFenceSummaryDto))]
[JsonSerializable(typeof(TodoItemDto))]
[JsonSerializable(typeof(FenceInfoDto))]
[JsonSerializable(typeof(FenceItemDto))]
[JsonSerializable(typeof(DesktopEntryDto))]
[JsonSerializable(typeof(SearchHitDto))]
[JsonSerializable(typeof(MemoContentDto))]
[JsonSerializable(typeof(LayoutSnapshotDto))]
[JsonSerializable(typeof(AutoRuleDto))]
[JsonSerializable(typeof(DisplayDto))]
[JsonSerializable(typeof(OrganizePlanInput))]
[JsonSerializable(typeof(OrganizeReportDto))]
[JsonSerializable(typeof(OrganizeUndoLog))]
[JsonSerializable(typeof(JsonRpcRequest))]
[JsonSerializable(typeof(JsonRpcResponse))]
[JsonSerializable(typeof(JsonRpcError))]
[JsonSerializable(typeof(McpInitializeResult))]
[JsonSerializable(typeof(McpToolsListResult))]
[JsonSerializable(typeof(McpToolCallParams))]
[JsonSerializable(typeof(McpToolCallResult))]
internal sealed partial class IpcJsonContext : JsonSerializerContext
{
    /// <summary>
    /// 单行 UTF-8 直出（中文不转义为 \uXXXX，仍严格转义引号、反斜杠与换行符）。
    /// </summary>
    public static IpcJsonContext Compact { get; } = new(new JsonSerializerOptions
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    });
}
