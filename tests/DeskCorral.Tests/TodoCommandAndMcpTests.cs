using System.IO;
using System.Text;
using DeskCorral.Models;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class TodoCommandAndMcpTests
{
    [Fact]
    public void TodoCommandService_SupportsAddBatchUpdateCompleteDeleteAndReminders()
    {
        var now = new DateTime(2026, 12, 2, 10, 0, 0);
        var settings = new AppSettings
        {
            Fences =
            [
                new FenceData
                {
                    Id = "m1",
                    Title = "工作笔记",
                    Kind = FenceKind.Memo,
                    MemoMode = MemoMode.PlainText,
                    MemoText = "原有随手记"
                }
            ]
        };

        // 1. 向原本是 PlainText 的备忘录添加待办：应无损保留原有内容转为清单
        var addRes = TodoCommandService.Execute(settings, new IpcCommandRequest
        {
            Op = "todo.add",
            Fence = "工作笔记",
            Text = "回复 Outlook 采购审批",
            Priority = "high",
            DueDate = "tomorrow",
            ReminderAt = "2026-12-02 09:50"
        }, now);

        Assert.True(addRes.Mutated);
        Assert.True(addRes.Response.Ok);
        var memo = settings.Fences[0];
        Assert.Equal(MemoMode.Checklist, memo.MemoMode);
        Assert.Equal(2, memo.MemoChecklist.Count);
        Assert.Equal("原有随手记", memo.MemoChecklist[0].Text);
        Assert.Equal("回复 Outlook 采购审批", memo.MemoChecklist[1].Text);
        Assert.Equal(MemoPriority.High, memo.MemoChecklist[1].Priority);
        Assert.Equal("2026-12-03", memo.MemoChecklist[1].DueDate);
        Assert.Equal("2026-12-02T09:50", memo.MemoChecklist[1].ReminderAt);

        // 2. 到点提醒收集一次后标记 ReminderNotified = true，不重复触发
        var due1 = TodoCommandService.CollectDueReminders(settings, now);
        Assert.Single(due1);
        Assert.Equal("回复 Outlook 采购审批", due1[0].Text);
        var due2 = TodoCommandService.CollectDueReminders(settings, now.AddMinutes(1));
        Assert.Empty(due2);

        // 3. 批量写入到新围栏（自动建围栏）
        var batchRes = TodoCommandService.Execute(settings, new IpcCommandRequest
        {
            Op = "todo.batchAdd",
            Fence = "Copilot 行动项",
            Items =
            [
                new TodoBatchInputItem { Text = "整理季度报告", DueDate = "2026-12-01" },
                new TodoBatchInputItem { Text = "约客户周会", Priority = "medium" }
            ]
        }, now);
        Assert.True(batchRes.Response.Ok);
        Assert.Equal(2, batchRes.Response.AffectedCount);
        Assert.Single(batchRes.CreatedFenceIds);

        // 4. 筛选逾期项
        var overdueRes = TodoCommandService.Execute(settings, new IpcCommandRequest
        {
            Op = "todo.list",
            OverdueOnly = true
        }, now);
        var overdue = Assert.Single(overdueRes.Response.Todos!);
        Assert.Equal("整理季度报告", overdue.Text);

        // 5. 完成 + 修改 + 删除
        string targetId = memo.MemoChecklist[1].Id;
        var doneRes = TodoCommandService.Execute(settings, new IpcCommandRequest
        {
            Op = "todo.complete",
            Id = targetId[..8]
        }, now);
        Assert.True(doneRes.Response.Ok);
        Assert.True(memo.MemoChecklist[1].IsCompleted);

        var updRes = TodoCommandService.Execute(settings, new IpcCommandRequest
        {
            Op = "todo.update",
            Id = targetId,
            DueDate = "clear",
            ReminderAt = "14:30",
            Completed = false
        }, now);
        Assert.True(updRes.Response.Ok);
        Assert.Null(memo.MemoChecklist[1].DueDate);
        Assert.Equal("2026-12-02T14:30", memo.MemoChecklist[1].ReminderAt);
        Assert.False(memo.MemoChecklist[1].IsCompleted);

        var delRes = TodoCommandService.Execute(settings, new IpcCommandRequest
        {
            Op = "todo.delete",
            Id = targetId
        }, now);
        Assert.True(delRes.Response.Ok);
        Assert.Single(memo.MemoChecklist);
    }

    [Fact]
    public void TodoAdd_WithoutFence_NeverConvertsPlainTextMemo()
    {
        var notes = new FenceData
        {
            Id = "notes",
            Title = "会议笔记",
            Kind = FenceKind.Memo,
            MemoMode = MemoMode.PlainText,
            MemoText = "第一行\n第二行"
        };
        var settings = new AppSettings { Fences = [notes] };

        var res = TodoCommandService.Execute(settings, new IpcCommandRequest
        {
            Op = "todo.add",
            Text = "提交报销单"
        }, new DateTime(2026, 12, 2, 10, 0, 0));

        Assert.True(res.Response.Ok);
        Assert.Equal(MemoMode.PlainText, notes.MemoMode);
        Assert.Equal("第一行\n第二行", notes.MemoText);
        Assert.Empty(notes.MemoChecklist);

        var created = Assert.Single(res.CreatedFenceIds);
        var todoFence = settings.Fences.Single(f => f.Id == created);
        Assert.Equal(MemoMode.Checklist, todoFence.MemoMode);
        Assert.Equal("提交报销单", Assert.Single(todoFence.MemoChecklist).Text);
    }

    [Fact]
    public void CliRunner_ParseCommandLine_ParsesTodoAndFenceCommands()
    {
        Assert.True(CliRunner.IsHeadlessInvocation(["todo", "list"]));
        Assert.True(CliRunner.IsHeadlessInvocation(["--mcp"]));
        Assert.False(CliRunner.IsHeadlessInvocation(["--settings"]));

        var (req, json, err) = CliRunner.ParseCommandLine(
            ["todo", "add", "--fence", "今日待办", "--text", "提交报销单", "--due", "today", "--priority", "high", "--json"]);
        Assert.Null(err);
        Assert.True(json);
        Assert.NotNull(req);
        Assert.Equal("todo.add", req!.Op);
        Assert.Equal("今日待办", req.Fence);
        Assert.Equal("提交报销单", req.Text);
        Assert.Equal("high", req.Priority);
    }

    [Theory]
    [InlineData("memo")]
    [InlineData("todo")]
    public void ListTodos_ParsesFiltersAndJson(string root)
    {
        var (request, json, error) = CliRunner.ParseCommandLine(
            [root, "list", "--fence", "工作笔记", "--overdue", "--json"]);
        Assert.Null(error);
        Assert.True(json);
        Assert.NotNull(request);
        Assert.Equal("todo.list", request.Op);
        Assert.Equal("工作笔记", request.Fence);
        Assert.True(request.OverdueOnly);
    }

    [Fact]
    public void FenceList_ListsFences()
    {
        var (request, json, error) = CliRunner.ParseCommandLine(["fence", "list", "--json"]);
        Assert.Null(error);
        Assert.True(json);
        Assert.Equal("fence.list", request?.Op);
    }

    [Fact]
    public void McpMalformedJson_ReturnsParseErrorWithoutDispatch()
    {
        var response = McpStdioServer.HandleMessage("{", _ => throw new InvalidOperationException());
        Assert.Equal(-32700, response?.Error?.Code);
    }

    [Fact]
    public void UnknownOperation_ReturnsErrorWithoutMutation()
    {
        var result = TodoCommandService.Execute(new AppSettings(), new IpcCommandRequest { Op = "todo.unknown" }, DateTime.Today);
        Assert.False(result.Mutated);
        Assert.False(result.Response.Ok);
        Assert.Contains("todo.unknown", result.Response.Error);
    }

    [Fact]
    public async Task McpStdioServer_ProcessesInitializeToolsListAndToolsCallWithSingleLineNoBom()
    {
        var settings = new AppSettings
        {
            Fences =
            [
                new FenceData
                {
                    Id = "memo-1",
                    Title = "今日待办",
                    Kind = FenceKind.Memo,
                    MemoMode = MemoMode.Checklist
                }
            ]
        };

        string inputLines = string.Join('\n',
        [
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""",
            """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
            """{"jsonrpc":"2.0","id":"list-1","method":"tools/list"}""",
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"todo_add","arguments":{"text":"验证 MCP 写入","fence":"今日待办","priority":"High"}}}""",
            """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"todo_batch_add","arguments":{"items":[{"text":"坏类型","isPinned":"not_bool"}]}}}"""
        ]) + "\n";

        using var inputReader = new StringReader(inputLines);
        using var outMs = new MemoryStream();
        using var outWriter = new StreamWriter(outMs, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
        {
            AutoFlush = true,
            NewLine = "\n"
        };

        int exit = await McpStdioServer.RunAsync(
            inputReader,
            outWriter,
            req => TodoCommandService.Execute(settings, req).Response);

        Assert.Equal(0, exit);
        byte[] bytes = outMs.ToArray();
        // 禁止带 UTF-8 BOM
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);

        string[] responses = Encoding.UTF8.GetString(bytes).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(4, responses.Length); // notifications/initialized 不回包
        Assert.Contains("\"protocolVersion\":\"2024-11-05\"", responses[0]);
        Assert.Contains("\"todo_batch_add\"", responses[1]);
        using var doc = System.Text.Json.JsonDocument.Parse(responses[2]);
        string? innerText = doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString();
        Assert.NotNull(innerText);
        Assert.Contains("验证 MCP 写入", innerText);
        Assert.Single(settings.Fences[0].MemoChecklist);

        // 畸形 batch_add 参数应优雅返回 isError=true，不能崩溃退出
        using var errDoc = System.Text.Json.JsonDocument.Parse(responses[3]);
        Assert.True(errDoc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
    }
}
