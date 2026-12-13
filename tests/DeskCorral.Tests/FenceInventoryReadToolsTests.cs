using System.IO;
using System.Text;
using System.Text.Json;
using DeskCorral.Models;
using DeskCorral.Services;

namespace DeskCorral.Tests;

/// <summary>
/// MCP 只读工具第二批：fence_search / memo_read / layout_list_snapshots / rule_list。
/// </summary>
public sealed class FenceInventoryReadToolsTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static string Serialize(IpcCommandResponse resp) => JsonSerializer.Serialize(resp, JsonOptions);

    private static IReadOnlyList<DesktopEntry> NoDesktop() => [];

    private static AppSettings BuildSettings() => new()
    {
        Fences =
        [
            new FenceData
            {
                Id = "c1",
                Title = "项目",
                Kind = FenceKind.Custom,
                Items =
                [
                    new FenceItem
                    {
                        Id = "g1",
                        Kind = FenceItemKind.Group,
                        DisplayName = "财务",
                        Children =
                        [
                            new FenceItem { Id = "i1", DisplayName = "报价单2026.xlsx", TargetPath = @"C:\Users\alice\Desktop\报价单2026.xlsx" }
                        ]
                    },
                    new FenceItem { Id = "i2", DisplayName = "报价系统", TargetPath = "https://example.com/quote?token=secret" }
                ]
            },
            new FenceData
            {
                Id = "m1",
                Title = "会议记录",
                Kind = FenceKind.Memo,
                MemoMode = MemoMode.PlainText,
                MemoText = "周一例会\n确认报价单口径",
                MemoUpdatedAtUtc = new DateTime(2026, 12, 8, 2, 0, 0, DateTimeKind.Utc),
                MemoAttachments = [new MemoAttachment { FileName = "a.png" }]
            },
            new FenceData
            {
                Id = "m2",
                Title = "待办",
                Kind = FenceKind.Memo,
                MemoMode = MemoMode.Checklist,
                MemoChecklist =
                [
                    new MemoChecklistItem { Id = "t1", Text = "发报价单给客户" },
                    new MemoChecklistItem { Id = "t2", Text = "报销", IsCompleted = true }
                ]
            }
        ],
        LayoutSnapshots =
        [
            new LayoutSnapshot
            {
                Id = "L1",
                Name = "双屏开发",
                CreatedAtUtc = new DateTime(2026, 12, 1, 1, 0, 0, DateTimeKind.Utc),
                Fences = [new FenceBoundsSnapshot { FenceId = "c1" }, new FenceBoundsSnapshot { FenceId = "m1" }]
            }
        ],
        Rules =
        [
            new AutoRule { Id = "r1", Name = "表格", Extensions = ".xlsx,.csv", TargetFenceId = "c1" },
            new AutoRule { Id = "r2", Name = "孤儿规则", NameContains = "发票", TargetFenceId = "deleted", IsEnabled = false }
        ],
        AutoWatchDesktopForRules = true
    };

    [Fact]
    public void Search_FindsItemsInGroupsAndMemos_WithoutLeakingPathsOrUrls()
    {
        var settings = BuildSettings();
        var resp = FenceInventoryService.Execute(settings, new IpcCommandRequest { Op = "fence.search", Text = "报价" }, NoDesktop);

        Assert.True(resp.Ok);
        var hits = resp.SearchHits!;
        var file = hits.Single(h => h.Kind == "file" && h.Name == "报价单2026.xlsx");
        Assert.Equal("c1", file.FenceId);
        Assert.Equal(".xlsx", file.Ext);
        Assert.Equal(["财务"], file.GroupPath!);

        var url = hits.Single(h => h.Kind == "file" && h.Name == "报价系统");
        Assert.Null(url.Ext);

        var todo = hits.Single(h => h.Kind == "memo" && h.FenceId == "m2");
        Assert.Equal("t1", todo.MemoItemId);
        Assert.Contains(hits, h => h.Kind == "memo" && h.FenceId == "m1");

        string json = Serialize(resp);
        Assert.DoesNotContain(@":\\", json);
        Assert.DoesNotContain("alice", json);
        Assert.DoesNotContain("secret", json);
    }

    [Fact]
    public void Search_RejectsEmptyQuery_AndClampsLimit()
    {
        var settings = BuildSettings();
        var empty = FenceInventoryService.Execute(settings, new IpcCommandRequest { Op = "fence.search", Text = "  " }, NoDesktop);
        Assert.False(empty.Ok);

        var one = FenceInventoryService.Execute(settings, new IpcCommandRequest { Op = "fence.search", Text = "报价", Limit = 1 }, NoDesktop);
        Assert.Single(one.SearchHits!);
    }

    [Fact]
    public void Search_PortalFilesAreFoundButPathIsNotReturned()
    {
        string dir = Path.Combine(Path.GetTempPath(), "DeskCorralSearchTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "合同扫描件.pdf"), "x");
            var fences = new List<FenceData>
            {
                new() { Id = "p1", Title = "下载", Kind = FenceKind.FolderPortal, PortalPath = dir }
            };

            var resp = FenceInventoryService.Search(
                FenceSearchService.SnapshotFences(fences),
                new IpcCommandRequest { Op = "fence.search", Text = "合同" });

            var hit = Assert.Single(resp.SearchHits!, h => h.Kind == "file");
            Assert.Equal("FolderPortal", hit.FenceKind);
            Assert.Equal(".pdf", hit.Ext);
            Assert.DoesNotContain(dir, Serialize(resp));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ReadMemo_ReturnsPlainTextOrChecklistText()
    {
        var settings = BuildSettings();

        var plain = FenceInventoryService.Execute(settings, new IpcCommandRequest { Op = "memo.read", Fence = "会议记录" }, NoDesktop);
        Assert.True(plain.Ok);
        Assert.Equal("PlainText", plain.Memo!.Mode);
        Assert.Equal("周一例会\n确认报价单口径", plain.Memo.Text);
        Assert.Equal(1, plain.Memo.AttachmentCount);
        Assert.NotNull(plain.Memo.UpdatedAt);
        Assert.Null(plain.Memo.Truncated);

        var checklist = FenceInventoryService.Execute(settings, new IpcCommandRequest { Op = "memo.read", Fence = "m2" }, NoDesktop);
        Assert.Equal("Checklist", checklist.Memo!.Mode);
        Assert.Equal("发报价单给客户" + Environment.NewLine + "[x] 报销", checklist.Memo.Text);
    }

    [Fact]
    public void ReadMemo_HandlesMissingAmbiguousNonMemoAndOversizedMemos()
    {
        var settings = BuildSettings();

        Assert.False(FenceInventoryService.Execute(settings, new IpcCommandRequest { Op = "memo.read" }, NoDesktop).Ok);
        Assert.False(FenceInventoryService.Execute(settings, new IpcCommandRequest { Op = "memo.read", Fence = "不存在" }, NoDesktop).Ok);
        // 自定义围栏同名也不能当备忘录读
        Assert.False(FenceInventoryService.Execute(settings, new IpcCommandRequest { Op = "memo.read", Fence = "项目" }, NoDesktop).Ok);

        settings.Fences.Add(new FenceData { Id = "m3", Title = "会议记录", Kind = FenceKind.Memo });
        var dup = FenceInventoryService.Execute(settings, new IpcCommandRequest { Op = "memo.read", Fence = "会议记录" }, NoDesktop);
        Assert.False(dup.Ok);
        Assert.Contains("ID", dup.Error);

        settings.Fences.Add(new FenceData { Id = "big", Title = "长文", Kind = FenceKind.Memo, MemoText = new string('字', FenceInventoryService.MaxMemoChars + 10) });
        var big = FenceInventoryService.Execute(settings, new IpcCommandRequest { Op = "memo.read", Fence = "big" }, NoDesktop);
        Assert.True(big.Memo!.Truncated);
        Assert.Equal(FenceInventoryService.MaxMemoChars, big.Memo.Text.Length);
    }

    [Fact]
    public void ListLayoutsAndRules_ReturnSummariesWithoutMutatingSettings()
    {
        var settings = BuildSettings();
        byte[] before = ConfigFileStore.SerializeToUtf8Bytes(settings);

        var layouts = FenceInventoryService.Execute(settings, new IpcCommandRequest { Op = "layout.list" }, NoDesktop);
        var layout = Assert.Single(layouts.LayoutSnapshots!);
        Assert.Equal("双屏开发", layout.Name);
        Assert.Equal(2, layout.FenceCount);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}$", layout.CreatedAt);

        var rules = FenceInventoryService.Execute(settings, new IpcCommandRequest { Op = "rule.list" }, NoDesktop);
        Assert.True(rules.AutoWatchDesktopForRules);
        Assert.Equal(2, rules.TotalCount);
        var r1 = rules.Rules!.Single(r => r.Id == "r1");
        Assert.Equal("项目", r1.TargetFenceTitle);
        Assert.Equal(".xlsx,.csv", r1.Extensions);
        Assert.Null(r1.NameContains);
        var r2 = rules.Rules!.Single(r => r.Id == "r2");
        Assert.Null(r2.TargetFenceTitle);
        Assert.False(r2.IsEnabled);
        Assert.Equal("发票", r2.NameContains);

        Assert.Equal(before, ConfigFileStore.SerializeToUtf8Bytes(settings));
        Assert.True(FenceInventoryService.IsSearch(new IpcCommandRequest { Op = "Fence.Search" }));
        Assert.All(["fence.search", "memo.read", "layout.list", "rule.list"], op => Assert.True(FenceInventoryService.IsInventoryOp(op)));
    }

    [Fact]
    public async Task McpServer_ExposesReadToolsAndMapsArguments()
    {
        var captured = new List<IpcCommandRequest>();
        string input = string.Join('\n',
        [
            """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""",
            """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"fence_search","arguments":{"query":"报价","limit":5}}}""",
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"memo_read","arguments":{"fence":"会议记录"}}}""",
            """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"layout_list_snapshots","arguments":{}}}""",
            """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"rule_list"}}"""
        ]) + "\n";

        using var reader = new StringReader(input);
        using var ms = new MemoryStream();
        using var writer = new StreamWriter(ms, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };

        await McpStdioServer.RunAsync(reader, writer, req =>
        {
            captured.Add(req);
            return new IpcCommandResponse { Ok = true };
        });

        string toolsList = Encoding.UTF8.GetString(ms.ToArray()).Split('\n')[0];
        foreach (string tool in new[] { "fence_search", "memo_read", "layout_list_snapshots", "rule_list" })
            Assert.Contains($"\"{tool}\"", toolsList);
        Assert.Equal(19, JsonDocument.Parse(toolsList).RootElement.GetProperty("result").GetProperty("tools").GetArrayLength());

        Assert.Equal(["fence.search", "memo.read", "layout.list", "rule.list"], captured.Select(c => c.Op));
        Assert.Equal("报价", captured[0].Text);
        Assert.Equal(5, captured[0].Limit);
        Assert.Equal("会议记录", captured[1].Fence);
    }
}
