using System.IO;
using System.Text;
using System.Text.Json;

namespace DeskCorral.Services;

/// <summary>
/// 零依赖标准 MCP (Model Context Protocol) stdio JSON-RPC 2.0 服务端。
/// 运行期间 stdout 严格只输出单行无 BOM UTF-8 JSON-RPC 帧；工具调用经由本机 Named Pipe 转发（未运行主程序时自动离线落盘）。
/// </summary>
public static class McpStdioServer
{
    public static async Task<int> RunAsync(
        TextReader? customInput = null,
        TextWriter? customOutput = null,
        Func<IpcCommandRequest, IpcCommandResponse>? dispatcher = null,
        CancellationToken cancellationToken = default)
    {
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        TextReader reader = customInput ?? new StreamReader(Console.OpenStandardInput(), utf8NoBom, detectEncodingFromByteOrderMarks: true);
        TextWriter writer = customOutput ?? new StreamWriter(Console.OpenStandardOutput(), utf8NoBom)
        {
            AutoFlush = true,
            NewLine = "\n"
        };
        Func<IpcCommandRequest, IpcCommandResponse> dispatch = dispatcher ?? CliRunner.DispatchCommand;

        while (!cancellationToken.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line == null)
                break;

            if (string.IsNullOrWhiteSpace(line))
                continue;

            JsonRpcResponse? response = HandleMessage(line, dispatch);
            if (response != null)
            {
                string json = JsonSerializer.Serialize(response, IpcJsonContext.Compact.JsonRpcResponse);
                await writer.WriteLineAsync(json).ConfigureAwait(false);
                await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        return 0;
    }

    public static JsonRpcResponse? HandleMessage(
        string rawLine,
        Func<IpcCommandRequest, IpcCommandResponse> dispatch)
    {
        JsonRpcRequest? req;
        try
        {
            req = JsonSerializer.Deserialize(rawLine, IpcJsonContext.Default.JsonRpcRequest);
        }
        catch
        {
            return new JsonRpcResponse
            {
                Id = null,
                Error = new JsonRpcError { Code = -32700, Message = "Parse error" }
            };
        }

        if (req == null || string.IsNullOrWhiteSpace(req.Method))
        {
            return req?.Id is { ValueKind: not JsonValueKind.Null and not JsonValueKind.Undefined }
                ? new JsonRpcResponse { Id = req.Id, Error = new JsonRpcError { Code = -32600, Message = "Invalid Request" } }
                : null;
        }

        // JSON-RPC 通知（无 id）不回写响应
        bool isNotification = req.Id is null || req.Id.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined;
        if (req.Method.StartsWith("notifications/", StringComparison.Ordinal) || isNotification && req.Method == "initialized")
            return null;

        object? result;
        switch (req.Method)
        {
            case "initialize":
                result = new McpInitializeResult();
                break;

            case "ping":
                result = new McpToolCallResult();
                break;

            case "tools/list":
                result = BuildToolsList();
                break;

            case "tools/call":
                result = HandleToolCall(req.Params, dispatch);
                break;

            default:
                if (isNotification) return null;
                return new JsonRpcResponse
                {
                    Id = req.Id,
                    Error = new JsonRpcError { Code = -32601, Message = $"Method not found: {req.Method}" }
                };
        }

        if (isNotification) return null;
        return new JsonRpcResponse
        {
            Id = req.Id,
            Result = result
        };
    }

    private static McpToolCallResult HandleToolCall(
        JsonElement? rawParams,
        Func<IpcCommandRequest, IpcCommandResponse> dispatch)
    {
        if (rawParams is not { ValueKind: JsonValueKind.Object } paramObj)
        {
            return ToolError("Missing tools/call params.");
        }

        McpToolCallParams? callParams;
        try
        {
            callParams = JsonSerializer.Deserialize(paramObj.GetRawText(), IpcJsonContext.Default.McpToolCallParams);
        }
        catch
        {
            return ToolError("Invalid tools/call params.");
        }

        if (callParams == null || string.IsNullOrWhiteSpace(callParams.Name))
            return ToolError("Missing tool name.");

        var (ipcReq, argError) = MapToolToIpcRequest(callParams.Name, callParams.Arguments);
        if (argError != null)
            return ToolError(argError);
        if (ipcReq == null)
            return ToolError($"Unknown tool: {callParams.Name}");

        var resp = dispatch(ipcReq);
        string payload = JsonSerializer.Serialize(resp, IpcJsonContext.Compact.IpcCommandResponse);
        return new McpToolCallResult
        {
            IsError = resp.Ok ? null : true,
            Content = [new McpTextContent { Text = payload }]
        };
    }

    private static (IpcCommandRequest? Request, string? Error) MapToolToIpcRequest(string toolName, JsonElement? args)
    {
        string? GetStr(string prop) =>
            args is { ValueKind: JsonValueKind.Object } obj &&
            obj.TryGetProperty(prop, out var el) &&
            el.ValueKind == JsonValueKind.String
                ? el.GetString()
                : null;

        bool? GetBool(string prop) =>
            args is { ValueKind: JsonValueKind.Object } obj &&
            obj.TryGetProperty(prop, out var el) &&
            el.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? el.GetBoolean()
                : null;

        int? GetInt(string prop) =>
            args is { ValueKind: JsonValueKind.Object } obj &&
            obj.TryGetProperty(prop, out var el) &&
            el.ValueKind == JsonValueKind.Number &&
            el.TryGetInt32(out int v)
                ? v
                : null;

        switch (toolName)
        {
            case "fence_list_memos":
                return (new IpcCommandRequest { Op = "fence.list" }, null);

            case "fence_list":
                return (new IpcCommandRequest
                {
                    Op = "fence.listAll",
                    Fence = GetStr("fence"),
                    IncludeItems = GetBool("includeItems")
                }, null);

            case "fence_search":
                return (new IpcCommandRequest
                {
                    Op = "fence.search",
                    Text = GetStr("query"),
                    Limit = GetInt("limit")
                }, null);

            case "memo_read":
                return (new IpcCommandRequest { Op = "memo.read", Fence = GetStr("fence") }, null);

            case "layout_list_snapshots":
                return (new IpcCommandRequest { Op = "layout.list" }, null);

            case "rule_list":
                return (new IpcCommandRequest { Op = "rule.list" }, null);

            case "display_list":
                return (new IpcCommandRequest { Op = FenceInventoryService.OpListDisplays }, null);

            case "organize_get_preferences":
                return (new IpcCommandRequest { Op = FenceInventoryService.OpGetPreferences }, null);

            case "organize_set_preferences":
                return (new IpcCommandRequest { Op = OrganizePlanService.OpSetPreferences, Text = GetStr("text") ?? string.Empty }, null);

            case "desktop_plan_organize":
            {
                OrganizePlanInput? plan = null;
                if (args is { ValueKind: JsonValueKind.Object } planArgs)
                {
                    if (planArgs.TryGetProperty("operations", out var opsEl) && opsEl.ValueKind != JsonValueKind.Array)
                        return (null, "Invalid arguments: 'operations' must be a JSON array.");
                    try
                    {
                        plan = JsonSerializer.Deserialize(planArgs.GetRawText(), IpcJsonContext.Default.OrganizePlanInput);
                    }
                    catch (JsonException ex)
                    {
                        return (null, $"Invalid 'operations' schema: {ex.Message}");
                    }
                }
                return (new IpcCommandRequest { Op = OrganizePlanService.OpPlan, Plan = plan }, null);
            }

            case "desktop_apply_plan":
                return (new IpcCommandRequest { Op = OrganizePlanService.OpApply, PlanId = GetStr("planId") }, null);

            case "desktop_undo_organize":
                return (new IpcCommandRequest { Op = OrganizePlanService.OpUndo, UndoId = GetStr("undoId") }, null);

            case "desktop_list_unorganized":
                return (new IpcCommandRequest
                {
                    Op = "desktop.listUnorganized",
                    Cursor = GetStr("cursor"),
                    Limit = GetInt("limit")
                }, null);

            case "todo_list":
                return (new IpcCommandRequest
                {
                    Op = "todo.list",
                    Fence = GetStr("fence"),
                    Status = GetStr("status"),
                    Priority = GetStr("priority"),
                    OverdueOnly = GetBool("overdueOnly")
                }, null);

            case "todo_add":
                return (new IpcCommandRequest
                {
                    Op = "todo.add",
                    Fence = GetStr("fence"),
                    Text = GetStr("text"),
                    Priority = GetStr("priority"),
                    DueDate = GetStr("dueDate"),
                    ReminderAt = GetStr("reminderAt"),
                    IsPinned = GetBool("isPinned")
                }, null);

            case "todo_batch_add":
            {
                List<TodoBatchInputItem>? items = null;
                if (args is { ValueKind: JsonValueKind.Object } obj &&
                    obj.TryGetProperty("items", out var itemsEl))
                {
                    if (itemsEl.ValueKind != JsonValueKind.Array)
                        return (null, "Invalid arguments: 'items' must be a JSON array.");
                    try
                    {
                        items = JsonSerializer.Deserialize(itemsEl.GetRawText(), IpcJsonContext.Default.ListTodoBatchInputItem);
                    }
                    catch (JsonException ex)
                    {
                        return (null, $"Invalid 'items' schema: {ex.Message}");
                    }
                }
                return (new IpcCommandRequest
                {
                    Op = "todo.batchAdd",
                    Fence = GetStr("fence"),
                    Items = items
                }, null);
            }

            case "todo_update":
                return (new IpcCommandRequest
                {
                    Op = "todo.update",
                    Fence = GetStr("fence"),
                    Id = GetStr("id"),
                    Text = GetStr("text"),
                    Priority = GetStr("priority"),
                    DueDate = GetStr("dueDate"),
                    ReminderAt = GetStr("reminderAt"),
                    IsPinned = GetBool("isPinned"),
                    Completed = GetBool("completed")
                }, null);

            case "todo_complete":
                return (new IpcCommandRequest
                {
                    Op = "todo.complete",
                    Fence = GetStr("fence"),
                    Id = GetStr("id"),
                    Text = GetStr("text"),
                    Completed = GetBool("completed") ?? true
                }, null);

            case "todo_delete":
                return (new IpcCommandRequest
                {
                    Op = "todo.delete",
                    Fence = GetStr("fence"),
                    Id = GetStr("id"),
                    Text = GetStr("text")
                }, null);

            default:
                return (null, null);
        }
    }

    private static McpToolCallResult ToolError(string message) => new()
    {
        IsError = true,
        Content = [new McpTextContent { Text = message }]
    };

    private static McpToolsListResult BuildToolsList() => new()
    {
        Tools =
        [
            new McpToolDescriptor
            {
                Name = "fence_list",
                Description = "只读：列出桌面上所有围栏（自定义围栏、文件夹传送门、时钟、备忘录）的 ID、标题、类型、条目数、是否锁定、位置尺寸（DIP）与配色（底色、标题栏色、不透明度）。" +
                              "includeItems=true 时附带自定义围栏的条目树（ref、显示名、扩展名、子组）。不返回任何本地路径，不做任何修改。",
                InputSchema = new McpInputSchema
                {
                    Properties = new Dictionary<string, McpSchemaProperty>
                    {
                        ["fence"] = new() { Type = "string", Description = "只看某个围栏：标题或 ID（可选）" },
                        ["includeItems"] = new() { Type = "boolean", Description = "是否附带自定义围栏的条目树（默认 false）" }
                    }
                }
            },
            new McpToolDescriptor
            {
                Name = "desktop_list_unorganized",
                Description = "只读：列出用户桌面与公用桌面上还没被任何围栏收纳的文件和文件夹（名称、扩展名、大小、修改时间、不透明 ref），" +
                              "用于给出整理建议。按名称排序、分页返回；不返回任何本地路径，不移动、不修改任何文件。",
                InputSchema = new McpInputSchema
                {
                    Properties = new Dictionary<string, McpSchemaProperty>
                    {
                        ["limit"] = new() { Type = "integer", Description = $"单页条数，默认 {FenceInventoryService.DefaultLimit}，上限 {FenceInventoryService.MaxLimit}" },
                        ["cursor"] = new() { Type = "string", Description = "上一页返回的 nextCursor，用于翻页" }
                    }
                }
            },
            new McpToolDescriptor
            {
                Name = "fence_search",
                Description = "只读：按关键词跨围栏检索（自定义围栏条目、子组、文件夹传送门里的文件、备忘录内容与待办、围栏标题），" +
                              "支持多个空格分隔的词与模糊匹配，按相关度排序。返回所在围栏、显示名、扩展名与子组路径，不返回本地路径。",
                InputSchema = new McpInputSchema
                {
                    Properties = new Dictionary<string, McpSchemaProperty>
                    {
                        ["query"] = new() { Type = "string", Description = "检索关键词，如“报价单 2026”" },
                        ["limit"] = new() { Type = "integer", Description = $"最多返回条数，默认 {FenceInventoryService.DefaultSearchLimit}，上限 {FenceInventoryService.MaxSearchLimit}" }
                    },
                    Required = ["query"]
                }
            },
            new McpToolDescriptor
            {
                Name = "memo_read",
                Description = "只读：读取一个备忘录围栏的全文（便签模式为原文；清单模式转成每行一条的文本）。" +
                              $"超过 {FenceInventoryService.MaxMemoChars} 字会截断。只想看待办请用 todo_list。",
                InputSchema = new McpInputSchema
                {
                    Properties = new Dictionary<string, McpSchemaProperty>
                    {
                        ["fence"] = new() { Type = "string", Description = "备忘录围栏的标题或 ID" }
                    },
                    Required = ["fence"]
                }
            },
            new McpToolDescriptor
            {
                Name = "layout_list_snapshots",
                Description = "只读：列出用户保存过的命名布局方案（ID、名称、保存时间、包含的围栏数）。不能切换布局。",
                InputSchema = new McpInputSchema { Properties = new Dictionary<string, McpSchemaProperty>() }
            },
            new McpToolDescriptor
            {
                Name = "rule_list",
                Description = "只读：列出自动归类规则（按扩展名或名称关键词把桌面文件归入哪个围栏、是否启用），" +
                              "以及是否开启了桌面实时监听。targetFenceTitle 为空表示目标围栏已不存在、规则不会生效。",
                InputSchema = new McpInputSchema { Properties = new Dictionary<string, McpSchemaProperty>() }
            },
            new McpToolDescriptor
            {
                Name = "display_list",
                Description = "只读：列出显示器（编号，主屏为 1）的分辨率、缩放、整屏范围 bounds 与可用区域 workArea（已扣除任务栏），" +
                              "以及每块屏上有哪些围栏。坐标单位 DIP，与 fence_list 的 left/top/width/height 同一坐标系，用于规划围栏摆放。需主程序在运行。",
                InputSchema = new McpInputSchema { Properties = new Dictionary<string, McpSchemaProperty>() }
            },
            new McpToolDescriptor
            {
                Name = "organize_get_preferences",
                Description = "只读：读取用户的围栏整理偏好说明（例如“按项目分”“截图单独放”“某围栏别动”）以及是否允许 AI 整理。" +
                              "提交整理计划前应先读一遍并遵守。",
                InputSchema = new McpInputSchema { Properties = new Dictionary<string, McpSchemaProperty>() }
            },
            new McpToolDescriptor
            {
                Name = "organize_set_preferences",
                Description = "用整段新文本替换用户的整理偏好说明（最多 2000 字）。只在用户明确表达长期偏好（如“以后都这样分”）时调用；" +
                              "应先用 organize_get_preferences 读出原文，在其基础上合并修改后整段提交。DeskCorral 会弹窗请用户确认，需主程序在运行。",
                InputSchema = new McpInputSchema
                {
                    Properties = new Dictionary<string, McpSchemaProperty>
                    {
                        ["text"] = new() { Type = "string", Description = "完整的新偏好说明（会替换原文；空字符串表示清空）" }
                    },
                    Required = ["text"]
                }
            },
            new McpToolDescriptor
            {
                Name = "desktop_plan_organize",
                Description = "提交一份围栏整理计划并预览（不会执行）。只调整围栏结构，绝不移动、改名或删除文件。" +
                              "操作按顺序执行，后面的操作可用前面 create_fence / create_group 的 key 作为目标：" +
                              "create_fence{key,title}、create_group{key,in,title}、add{item:桌面 ref(d:…),to}、" +
                              "move{item:围栏内条目 ref,to}、create_rule{title,extensions|nameContains,to:围栏}、" +
                              "place{fence:key 或已有围栏 ID,left,top,width,height}（调整位置与尺寸）、" +
                              "style{fence,preset|tintColor,headerColor,opacity}（改配色：preset 为预设 ID，tintColor/headerColor 为 #RRGGBB，只给底色时自动搭配标题栏色，opacity 为 0.10–1.00）。" +
                              $"配色预设：{string.Join("、", FencePalette.Presets.Select(p => $"{p.Id}（{p.Name}）"))}。" +
                              "create_fence 也可带 left/top/width/height，不带则自动排开。" +
                              "to / in 可以是本计划的 key、已有自定义围栏 ID 或子组 ref（来自 fence_list includeItems=true）。" +
                              "坐标单位为 DIP，与 fence_list、display_list 同一坐标系；先用 display_list 看每块屏的可用区域（workArea）再排布，" +
                              "超出屏幕的会被收进屏幕内，与其他围栏重叠会在 notes 里提醒。锁定或贴边收起的围栏不能移动。" +
                              $"一次最多 {OrganizePlanService.MaxOperations} 条操作、{OrganizePlanService.MaxNewFences} 个新围栏。" +
                              "返回 planId、变更清单与被跳过的操作及原因；把变更概要告诉用户后再调用 desktop_apply_plan。",
                InputSchema = new McpInputSchema
                {
                    Properties = new Dictionary<string, McpSchemaProperty>
                    {
                        ["summary"] = new() { Type = "string", Description = "一句话说明这次整理的思路，会显示在用户的确认框里" },
                        ["operations"] = new()
                        {
                            Type = "array",
                            Description = "整理操作列表（按顺序执行）",
                            Items = new McpInputSchema
                            {
                                Properties = new Dictionary<string, McpSchemaProperty>
                                {
                                    ["op"] = new() { Type = "string", Description = "操作类型", Enum = ["create_fence", "create_group", "add", "move", "create_rule", "place", "style"] },
                                    ["key"] = new() { Type = "string", Description = "create_fence / create_group：本计划内的引用名" },
                                    ["title"] = new() { Type = "string", Description = "围栏 / 子组标题，或规则名称（≤40 字）" },
                                    ["item"] = new() { Type = "string", Description = "add：桌面条目 ref（d:…）；move：围栏内条目 ref" },
                                    ["to"] = new() { Type = "string", Description = "目标：key、自定义围栏 ID 或子组 ref" },
                                    ["in"] = new() { Type = "string", Description = "create_group：建在哪个围栏或子组里（同 to）" },
                                    ["extensions"] = new() { Type = "string", Description = "create_rule：扩展名，逗号分隔，如 \".png,.jpg\"" },
                                    ["nameContains"] = new() { Type = "string", Description = "create_rule：文件名包含的关键词" },
                                    ["fence"] = new() { Type = "string", Description = "place / style：目标围栏（本计划的 key 或已有围栏 ID）" },
                                    ["preset"] = new() { Type = "string", Description = "style：配色预设 ID，如 deep-ocean、frost-white" },
                                    ["tintColor"] = new() { Type = "string", Description = "style：底色 #RRGGBB" },
                                    ["headerColor"] = new() { Type = "string", Description = "style：标题栏颜色 #RRGGBB（可省略，按底色自动搭配）" },
                                    ["opacity"] = new() { Type = "number", Description = "style：背景不透明度 0.10–1.00" },
                                    ["left"] = new() { Type = "number", Description = "create_fence / place：左边 x（DIP）" },
                                    ["top"] = new() { Type = "number", Description = "create_fence / place：上边 y（DIP）" },
                                    ["width"] = new() { Type = "number", Description = "create_fence / place：宽度（DIP，最小 200）" },
                                    ["height"] = new() { Type = "number", Description = "create_fence / place：高度（DIP，最小 120）" }
                                },
                                Required = ["op"]
                            }
                        }
                    },
                    Required = ["summary", "operations"]
                }
            },
            new McpToolDescriptor
            {
                Name = "desktop_apply_plan",
                Description = "执行一份已预览的整理计划。DeskCorral 会弹窗请用户确认（45 秒无响应视为取消），需主程序在运行。" +
                              "执行时逐条重新校验，已失效的操作会被跳过并说明原因。返回执行结果与 undoId。",
                InputSchema = new McpInputSchema
                {
                    Properties = new Dictionary<string, McpSchemaProperty>
                    {
                        ["planId"] = new() { Type = "string", Description = "desktop_plan_organize 返回的 planId（10 分钟内有效）" }
                    },
                    Required = ["planId"]
                }
            },
            new McpToolDescriptor
            {
                Name = "desktop_undo_organize",
                Description = "撤销一次 AI 整理：移除收纳进来的条目引用、把移动过的条目移回原处、删除新建的规则，" +
                              "并删除已经空了的新围栏和新子组（用户后来放了东西的会保留）。会弹窗请用户确认，需主程序在运行。",
                InputSchema = new McpInputSchema
                {
                    Properties = new Dictionary<string, McpSchemaProperty>
                    {
                        ["undoId"] = new() { Type = "string", Description = "desktop_apply_plan 返回的 undoId（留空为最近一次，只保留最近 5 次）" }
                    }
                }
            },
            new McpToolDescriptor
            {
                Name = "fence_list_memos",
                Description = "列出桌面所有备忘录围栏及其待办数量统计",
                InputSchema = new McpInputSchema { Properties = new Dictionary<string, McpSchemaProperty>() }
            },
            new McpToolDescriptor
            {
                Name = "todo_list",
                Description = "查询桌面备忘录待办事项，支持按围栏名称/ID、完成状态、优先级和是否逾期筛选",
                InputSchema = new McpInputSchema
                {
                    Properties = new Dictionary<string, McpSchemaProperty>
                    {
                        ["fence"] = new() { Type = "string", Description = "备忘录围栏标题或 ID（留空则查询全部）" },
                        ["status"] = new() { Type = "string", Description = "完成状态筛选", Enum = ["all", "pending", "completed"] },
                        ["priority"] = new() { Type = "string", Description = "优先级筛选", Enum = ["None", "Medium", "High"] },
                        ["overdueOnly"] = new() { Type = "boolean", Description = "是否仅返回已逾期的未完成待办" }
                    }
                }
            },
            new McpToolDescriptor
            {
                Name = "todo_add",
                Description = "向桌面备忘录新增一条待办事项（指定围栏不存在时自动创建）",
                InputSchema = new McpInputSchema
                {
                    Properties = new Dictionary<string, McpSchemaProperty>
                    {
                        ["text"] = new() { Type = "string", Description = "待办文本内容" },
                        ["fence"] = new() { Type = "string", Description = "目标备忘录围栏标题或 ID（可选，默认写入第一个清单备忘录）" },
                        ["priority"] = new() { Type = "string", Description = "优先级：None / Medium / High", Enum = ["None", "Medium", "High"] },
                        ["dueDate"] = new() { Type = "string", Description = "截止日期，支持 yyyy-MM-dd、today 或 tomorrow" },
                        ["reminderAt"] = new() { Type = "string", Description = "本地提醒时间，支持 yyyy-MM-dd HH:mm 或 HH:mm" },
                        ["isPinned"] = new() { Type = "boolean", Description = "是否置顶" }
                    },
                    Required = ["text"]
                }
            },
            new McpToolDescriptor
            {
                Name = "todo_batch_add",
                Description = "批量写入多条待办事项到桌面备忘录（适合将会议/邮件整理出的行动项一次性写入）",
                InputSchema = new McpInputSchema
                {
                    Properties = new Dictionary<string, McpSchemaProperty>
                    {
                        ["fence"] = new() { Type = "string", Description = "目标备忘录围栏标题或 ID" },
                        ["items"] = new()
                        {
                            Type = "array",
                            Description = "待办列表",
                            Items = new McpInputSchema
                            {
                                Properties = new Dictionary<string, McpSchemaProperty>
                                {
                                    ["text"] = new() { Type = "string", Description = "待办文本" },
                                    ["priority"] = new() { Type = "string", Description = "None / Medium / High" },
                                    ["dueDate"] = new() { Type = "string", Description = "yyyy-MM-dd / today / tomorrow" },
                                    ["reminderAt"] = new() { Type = "string", Description = "yyyy-MM-dd HH:mm / HH:mm" },
                                    ["isPinned"] = new() { Type = "boolean", Description = "是否置顶" }
                                },
                                Required = ["text"]
                            }
                        }
                    },
                    Required = ["items"]
                }
            },
            new McpToolDescriptor
            {
                Name = "todo_update",
                Description = "修改已有待办的文本、截止日期（支持延期或传 clear 清除）、提醒时间、优先级或置顶状态",
                InputSchema = new McpInputSchema
                {
                    Properties = new Dictionary<string, McpSchemaProperty>
                    {
                        ["id"] = new() { Type = "string", Description = "待办 ID 或唯一前缀" },
                        ["fence"] = new() { Type = "string", Description = "可选围栏限定" },
                        ["text"] = new() { Type = "string", Description = "新的待办文本" },
                        ["dueDate"] = new() { Type = "string", Description = "新截止日期或 clear" },
                        ["reminderAt"] = new() { Type = "string", Description = "新提醒时间或 clear" },
                        ["priority"] = new() { Type = "string", Description = "None / Medium / High" },
                        ["isPinned"] = new() { Type = "boolean", Description = "是否置顶" },
                        ["completed"] = new() { Type = "boolean", Description = "完成状态" }
                    },
                    Required = ["id"]
                }
            },
            new McpToolDescriptor
            {
                Name = "todo_complete",
                Description = "将指定待办标记为已完成（或传入 completed=false 取消完成）",
                InputSchema = new McpInputSchema
                {
                    Properties = new Dictionary<string, McpSchemaProperty>
                    {
                        ["id"] = new() { Type = "string", Description = "待办 ID 或唯一前缀" },
                        ["text"] = new() { Type = "string", Description = "若未传 id，可按待办关键词唯一匹配" },
                        ["fence"] = new() { Type = "string", Description = "可选围栏限定" },
                        ["completed"] = new() { Type = "boolean", Description = "true 完成 / false 恢复未完成" }
                    }
                }
            },
            new McpToolDescriptor
            {
                Name = "todo_delete",
                Description = "删除一条桌面待办事项",
                InputSchema = new McpInputSchema
                {
                    Properties = new Dictionary<string, McpSchemaProperty>
                    {
                        ["id"] = new() { Type = "string", Description = "待办 ID 或唯一前缀" },
                        ["text"] = new() { Type = "string", Description = "若未传 id，可按待办关键词唯一匹配" },
                        ["fence"] = new() { Type = "string", Description = "可选围栏限定" }
                    }
                }
            }
        ]
    };
}
