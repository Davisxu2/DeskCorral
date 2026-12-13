using System.IO;
using System.Text;
using System.Text.Json;
using DeskCorral.Models;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class FenceInventoryServiceTests
{
    private const string UserDesktop = @"C:\Users\alice\Desktop";

    private static DesktopEntry Entry(string name, bool isDir = false, string location = "user") =>
        new(
            FullPath: Path.Combine(UserDesktop, name),
            Name: name,
            Extension: isDir ? string.Empty : Path.GetExtension(name).ToLowerInvariant(),
            IsDirectory: isDir,
            SizeBytes: isDir ? 0 : 1024,
            LastWriteUtc: new DateTime(2026, 12, 1, 8, 30, 0, DateTimeKind.Utc),
            Location: location);

    private static AppSettings BuildSettings() => new()
    {
        Fences =
        [
            new FenceData
            {
                Id = "c1",
                Title = "项目",
                Kind = FenceKind.Custom,
                IsLocked = true,
                Items =
                [
                    new FenceItem { Id = "i1", DisplayName = "需求.docx", TargetPath = UserDesktop + @"\需求.docx" },
                    new FenceItem { Id = "i2", DisplayName = "官网", TargetPath = "https://example.com/secret-token" },
                    new FenceItem
                    {
                        Id = "g1",
                        Kind = FenceItemKind.Group,
                        DisplayName = "设计稿",
                        Children =
                        [
                            // 大小写不同 + 末尾反斜杠：仍应识别为已收纳
                            new FenceItem { Id = "i3", DisplayName = "素材", TargetPath = UserDesktop.ToUpperInvariant() + @"\素材\", IsDirectory = true }
                        ]
                    }
                ]
            },
            new FenceData { Id = "p1", Title = "下载", Kind = FenceKind.FolderPortal, PortalPath = UserDesktop + @"\下载中转" },
            new FenceData { Id = "m1", Title = "待办", Kind = FenceKind.Memo, MemoMode = MemoMode.Checklist, MemoChecklist = [new MemoChecklistItem { Text = "a" }] },
            new FenceData { Id = "k1", Title = "时钟", Kind = FenceKind.Clock }
        ]
    };

    private static IReadOnlyList<DesktopEntry> FakeDesktop() =>
    [
        Entry("需求.docx"),
        Entry("素材", isDir: true),
        Entry("下载中转", isDir: true),
        Entry("报销单.xlsx"),
        Entry("截图1.png"),
        Entry("论文", isDir: true),
        Entry("微信.lnk", location: "public")
    ];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static string Serialize(IpcCommandResponse resp) => JsonSerializer.Serialize(resp, JsonOptions);

    [Fact]
    public void ListFences_ReturnsAllKindsWithCountsAndNoPaths()
    {
        var settings = BuildSettings();
        var resp = FenceInventoryService.Execute(settings, new IpcCommandRequest { Op = "fence.listAll", IncludeItems = true }, FakeDesktop);

        Assert.True(resp.Ok);
        Assert.NotNull(resp.FenceInfos);
        Assert.Equal(4, resp.FenceInfos!.Count);

        var custom = resp.FenceInfos.Single(f => f.Id == "c1");
        Assert.Equal("Custom", custom.Kind);
        Assert.Equal(3, custom.ItemCount);
        Assert.Equal(1, custom.GroupCount);
        Assert.True(custom.IsLocked);
        Assert.NotNull(custom.Items);
        Assert.Equal(".docx", custom.Items![0].Ext);
        Assert.True(custom.Items[1].IsUrl);
        Assert.Null(custom.Items[1].Ext);
        var group = custom.Items[2];
        Assert.True(group.IsGroup);
        Assert.Equal("i3", Assert.Single(group.Children!).Ref);

        var portal = resp.FenceInfos.Single(f => f.Id == "p1");
        Assert.Equal("下载中转", portal.PortalFolderName);
        Assert.Null(portal.ItemCount);

        Assert.Equal(1, resp.FenceInfos.Single(f => f.Id == "m1").ItemCount);

        string json = Serialize(resp);
        Assert.DoesNotContain(@":\\", json);       // 无盘符路径
        Assert.DoesNotContain("alice", json);      // 无用户名
        Assert.DoesNotContain("secret-token", json); // 无网址
    }

    [Fact]
    public void ListFences_WithoutIncludeItems_OmitsItemTree_AndFiltersByTitleOrId()
    {
        var settings = BuildSettings();

        var all = FenceInventoryService.Execute(settings, new IpcCommandRequest { Op = "fence.listAll" }, FakeDesktop);
        Assert.All(all.FenceInfos!, f => Assert.Null(f.Items));

        var byTitle = FenceInventoryService.Execute(settings, new IpcCommandRequest { Op = "fence.listAll", Fence = " 项目 " }, FakeDesktop);
        Assert.Equal("c1", Assert.Single(byTitle.FenceInfos!).Id);

        var byId = FenceInventoryService.Execute(settings, new IpcCommandRequest { Op = "fence.listAll", Fence = "p1" }, FakeDesktop);
        Assert.Equal("p1", Assert.Single(byId.FenceInfos!).Id);

        var missing = FenceInventoryService.Execute(settings, new IpcCommandRequest { Op = "fence.listAll", Fence = "不存在" }, FakeDesktop);
        Assert.False(missing.Ok);
        Assert.Contains("不存在", missing.Error);
    }

    [Fact]
    public void ListUnorganized_ExcludesFencedEntriesNestedGroupsAndPortals()
    {
        var resp = FenceInventoryService.Execute(
            BuildSettings(),
            new IpcCommandRequest { Op = "desktop.listUnorganized" },
            FakeDesktop);

        Assert.True(resp.Ok);
        var names = resp.DesktopEntries!.Select(e => e.Name).ToList();
        Assert.Equal(["报销单.xlsx", "截图1.png", "论文", "微信.lnk"], names);
        Assert.Equal(4, resp.TotalCount);
        Assert.Null(resp.NextCursor);

        var folder = resp.DesktopEntries!.Single(e => e.Name == "论文");
        Assert.True(folder.IsDir);
        Assert.Null(folder.SizeBytes);
        Assert.Null(folder.Ext);

        var file = resp.DesktopEntries!.Single(e => e.Name == "报销单.xlsx");
        Assert.Equal(".xlsx", file.Ext);
        Assert.Equal(1024, file.SizeBytes);
        Assert.Equal(DesktopRef.For(UserDesktop + @"\报销单.xlsx"), file.Ref);
        Assert.Equal("public", resp.DesktopEntries!.Single(e => e.Name == "微信.lnk").Location);

        string json = Serialize(resp);
        Assert.DoesNotContain(@":\\", json);
        Assert.DoesNotContain("alice", json);
    }

    [Fact]
    public void ListUnorganized_PaginatesWithCursorAndClampsLimit()
    {
        var settings = new AppSettings();
        var desktop = Enumerable.Range(0, 7).Select(i => Entry($"f{i}.txt")).ToList();

        var p1 = FenceInventoryService.Execute(settings, new IpcCommandRequest { Op = "desktop.listUnorganized", Limit = 3 }, () => desktop);
        Assert.Equal(["f0.txt", "f1.txt", "f2.txt"], p1.DesktopEntries!.Select(e => e.Name));
        Assert.Equal(7, p1.TotalCount);
        Assert.Equal("3", p1.NextCursor);

        var p3 = FenceInventoryService.Execute(settings, new IpcCommandRequest { Op = "desktop.listUnorganized", Limit = 3, Cursor = "6" }, () => desktop);
        Assert.Equal("f6.txt", Assert.Single(p3.DesktopEntries!).Name);
        Assert.Null(p3.NextCursor);

        var clamped = FenceInventoryService.Execute(settings, new IpcCommandRequest { Op = "desktop.listUnorganized", Limit = 0 }, () => desktop);
        Assert.Single(clamped.DesktopEntries!);

        var bad = FenceInventoryService.Execute(settings, new IpcCommandRequest { Op = "desktop.listUnorganized", Cursor = "-1" }, () => desktop);
        Assert.False(bad.Ok);
    }

    [Fact]
    public void InventoryOps_NeverMutateSettings_AndOnlyListUnorganizedScansDesktop()
    {
        var settings = BuildSettings();
        byte[] before = ConfigFileStore.SerializeToUtf8Bytes(settings);
        int scans = 0;
        IReadOnlyList<DesktopEntry> Scan() { scans++; return FakeDesktop(); }

        FenceInventoryService.Execute(settings, new IpcCommandRequest { Op = "fence.listAll", IncludeItems = true }, Scan);
        Assert.Equal(0, scans);
        FenceInventoryService.Execute(settings, new IpcCommandRequest { Op = "desktop.listUnorganized" }, Scan);
        Assert.Equal(1, scans);

        Assert.Equal(before, ConfigFileStore.SerializeToUtf8Bytes(settings));
        Assert.True(FenceInventoryService.IsInventoryOp("FENCE.LISTALL"));
        Assert.False(FenceInventoryService.IsInventoryOp("fence.list"));
        Assert.True(FenceInventoryService.NeedsDesktopScan(new IpcCommandRequest { Op = "desktop.listUnorganized" }));
        Assert.False(FenceInventoryService.NeedsDesktopScan(new IpcCommandRequest { Op = "fence.listAll" }));
    }

    [Fact]
    public void AnnotateOutdatedInstance_AddsRestartHintOnlyForInventoryOpsRejectedByOldVersion()
    {
        var inventoryReq = new IpcCommandRequest { Op = "fence.listAll" };
        var annotated = CliRunner.AnnotateOutdatedInstance(inventoryReq,
            new IpcCommandResponse { Ok = false, Error = "不支持的操作：fence.listAll" });
        Assert.Contains("旧版本", annotated.Error);

        var todoReq = new IpcCommandRequest { Op = "todo.bogus" };
        var untouched = CliRunner.AnnotateOutdatedInstance(todoReq,
            new IpcCommandResponse { Ok = false, Error = "不支持的操作：todo.bogus" });
        Assert.DoesNotContain("旧版本", untouched.Error);

        var otherError = CliRunner.AnnotateOutdatedInstance(inventoryReq,
            new IpcCommandResponse { Ok = false, Error = "未找到围栏：x" });
        Assert.Equal("未找到围栏：x", otherError.Error);
    }

    [Fact]
    public void DesktopRef_IsStableCaseInsensitiveAndOpaque()
    {
        string a = DesktopRef.For(@"C:\Users\alice\Desktop\a.txt");
        string b = DesktopRef.For(@"c:\users\ALICE\desktop\A.TXT");
        Assert.Equal(a, b);
        Assert.StartsWith("d:", a);
        Assert.Equal(18, a.Length);
        Assert.DoesNotContain("alice", a);
        Assert.NotEqual(a, DesktopRef.For(@"C:\Users\alice\Desktop\b.txt"));
    }

    [Fact]
    public void ScanDirectory_SkipsHiddenAndSystemNames_AndLeavesFilesUntouched()
    {
        string dir = Path.Combine(Path.GetTempPath(), "DeskCorralInventoryTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "b.txt"), "x");
            File.WriteAllText(Path.Combine(dir, "A.pdf"), "x");
            File.WriteAllText(Path.Combine(dir, "desktop.ini"), "x");
            File.WriteAllText(Path.Combine(dir, "工具.lnk"), "x");
            string hidden = Path.Combine(dir, "secret.txt");
            File.WriteAllText(hidden, "x");
            File.SetAttributes(hidden, FileAttributes.Hidden);
            Directory.CreateDirectory(Path.Combine(dir, "资料"));

            var snapshotBefore = Directory.EnumerateFileSystemEntries(dir)
                .ToDictionary(p => p, p => File.GetLastWriteTimeUtc(p));

            var entries = SystemDesktopInventory.ScanDirectory(dir, "user", maxEntries: 100);
            var names = entries.Select(e => e.Name).ToList();

            Assert.Contains("A.pdf", names);
            Assert.Contains("b.txt", names);
            Assert.Contains("工具", names);   // .lnk 后缀按桌面习惯隐藏
            Assert.Contains("资料", names);
            Assert.DoesNotContain("desktop.ini", names);
            Assert.DoesNotContain("secret.txt", names);
            Assert.Equal(".lnk", entries.Single(e => e.Name == "工具").Extension);
            Assert.True(entries.Single(e => e.Name == "资料").IsDirectory);

            var capped = SystemDesktopInventory.ScanDirectory(dir, "user", maxEntries: 2);
            Assert.Equal(2, capped.Count);

            var snapshotAfter = Directory.EnumerateFileSystemEntries(dir)
                .ToDictionary(p => p, p => File.GetLastWriteTimeUtc(p));
            Assert.Equal(snapshotBefore, snapshotAfter);
        }
        finally
        {
            foreach (var f in Directory.EnumerateFiles(dir))
                File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task McpServer_ExposesInventoryToolsAndMapsArguments()
    {
        var captured = new List<IpcCommandRequest>();
        string input = string.Join('\n',
        [
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""",
            """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""",
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"fence_list","arguments":{"fence":"项目","includeItems":true}}}""",
            """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"desktop_list_unorganized","arguments":{"limit":50,"cursor":"100"}}}"""
        ]) + "\n";

        using var reader = new StringReader(input);
        using var ms = new MemoryStream();
        using var writer = new StreamWriter(ms, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };

        await McpStdioServer.RunAsync(reader, writer, req =>
        {
            captured.Add(req);
            return new IpcCommandResponse { Ok = true };
        });

        string[] lines = Encoding.UTF8.GetString(ms.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(4, lines.Length);
        Assert.Contains("\"name\":\"deskcorral\"", lines[0]);
        Assert.Contains("\"fence_list\"", lines[1]);
        Assert.Contains("\"desktop_list_unorganized\"", lines[1]);
        Assert.Contains("\"type\":\"integer\"", lines[1]);

        Assert.Equal(2, captured.Count);
        Assert.Equal("fence.listAll", captured[0].Op);
        Assert.Equal("项目", captured[0].Fence);
        Assert.True(captured[0].IncludeItems);
        Assert.Equal("desktop.listUnorganized", captured[1].Op);
        Assert.Equal(50, captured[1].Limit);
        Assert.Equal("100", captured[1].Cursor);
    }
}
