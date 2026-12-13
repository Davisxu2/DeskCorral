using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using DeskCorral.Models;
using DeskCorral.Services;

namespace DeskCorral.Tests;

/// <summary>
/// MCP 第二期：AI 整理计划的预览、执行、撤销与整理偏好。
/// </summary>
public sealed class OrganizePlanServiceTests : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly string _desktop = Path.Combine(Path.GetTempPath(), "of-organize-" + Guid.NewGuid().ToString("N"));

    public OrganizePlanServiceTests() => Directory.CreateDirectory(_desktop);

    public void Dispose()
    {
        try { Directory.Delete(_desktop, recursive: true); } catch { /* ignore */ }
    }

    private DesktopEntry Entry(string name, bool isDir = false) =>
        new(Path.Combine(_desktop, name), name, isDir ? string.Empty : Path.GetExtension(name), isDir, 10,
            new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), "user");

    private static string Ref(DesktopEntry e) => DesktopRef.For(e.FullPath);

    private static AppSettings BuildSettings() => new()
    {
        Fences =
        [
            new FenceData
            {
                Id = "work",
                Title = "工作",
                Kind = FenceKind.Custom,
                Items =
                [
                    new FenceItem { Id = "w1", DisplayName = "周报.docx", TargetPath = @"C:\x\周报.docx" },
                    new FenceItem
                    {
                        Id = "g1",
                        Kind = FenceItemKind.Group,
                        DisplayName = "截图",
                        Children = [new FenceItem { Id = "w2", DisplayName = "a.png", TargetPath = @"C:\x\a.png" }]
                    },
                    new FenceItem { Id = "w3", DisplayName = "b.png", TargetPath = @"C:\x\b.png" }
                ]
            },
            new FenceData { Id = "memo", Title = "便签", Kind = FenceKind.Memo }
        ]
    };

    /// <summary>两块屏：主屏 1920×1040 可用区，右侧副屏 1280×984。</summary>
    private static readonly IReadOnlyList<Rect> Monitors = [new Rect(0, 0, 1920, 1040), new Rect(1920, 0, 1280, 984)];

    private static FenceData CreateIn(AppSettings settings, string title, Rect? bounds = null)
    {
        var fence = new FenceData { Title = title, Kind = FenceKind.Custom };
        if (bounds is { } b)
        {
            fence.Left = b.Left; fence.Top = b.Top; fence.Width = b.Width; fence.Height = b.Height;
        }
        settings.Fences.Add(fence);
        return fence;
    }

    private static OrganizeOperationInput Op(string op, string? key = null, string? title = null, string? item = null,
        string? to = null, string? @in = null, string? ext = null, string? name = null) =>
        new() { Op = op, Key = key, Title = title, Item = item, To = to, In = @in, Extensions = ext, NameContains = name };

    private static string Snapshot(AppSettings s) => Encoding.UTF8.GetString(ConfigFileStore.SerializeToUtf8Bytes(s));

    [Fact]
    public void Preview_DoesNotMutateSettings_AndReportsChangesWithoutPaths()
    {
        var settings = BuildSettings();
        var report1 = Entry("报价单.xlsx");
        var desktop = new[] { report1 };
        string before = Snapshot(settings);

        var plan = new OrganizePlanInput
        {
            Summary = "按项目分",
            Operations =
            [
                Op("create_fence", key: "p", title: "项目 A"),
                Op("add", item: Ref(report1), to: "p"),
                Op("create_rule", title: "表格", ext: ".xlsx", to: "p")
            ]
        };
        var preview = OrganizePlanService.Preview(settings, plan, desktop, Monitors);

        Assert.Equal(before, Snapshot(settings));
        Assert.Equal(1, preview.CreatedFences);
        Assert.Equal(1, preview.AddedItems);
        Assert.Equal(1, preview.CreatedRules);
        Assert.Equal(0, preview.Skipped);
        Assert.Equal("新建 1 个围栏、收纳 1 项、新建 1 条规则", OrganizePlanService.DescribeCounts(preview));

        string json = JsonSerializer.Serialize(preview, JsonOptions);
        Assert.DoesNotContain(_desktop.Replace("\\", "\\\\"), json);
        Assert.DoesNotContain(":\\\\", json);
        Assert.Contains("报价单.xlsx", json);
    }

    [Fact]
    public void Run_BuildsFencesGroupsAndRules_AndNeverTouchesFiles()
    {
        var settings = BuildSettings();
        var file = Entry("设计稿.psd");
        var folder = Entry("项目B", isDir: true);
        File.WriteAllText(file.FullPath, "psd-bytes");
        Directory.CreateDirectory(folder.FullPath);
        string[] filesBefore = Directory.GetFileSystemEntries(_desktop, "*", SearchOption.AllDirectories);

        var plan = new OrganizePlanInput
        {
            Summary = "设计归档",
            Operations =
            [
                Op("create_fence", key: "d", title: "设计"),
                Op("create_group", key: "dg", @in: "d", title: "源文件"),
                Op("add", item: Ref(file), to: "dg"),
                Op("add", item: Ref(folder), to: "work"),
                Op("move", item: "w3", to: "g1"),
                Op("create_rule", title: "PSD", ext: ".psd", to: "d")
            ]
        };
        var result = OrganizePlanService.Run(settings, plan, [file, folder], Monitors, (t, b) => CreateIn(settings, t, b));

        Assert.Equal(0, result.Report.Skipped);
        var design = settings.Fences.Single(f => f.Title == "设计");
        var group = Assert.Single(design.Items);
        Assert.True(group.IsGroup);
        Assert.Equal(file.FullPath, Assert.Single(group.Children!).TargetPath);

        var work = settings.Fences.Single(f => f.Id == "work");
        Assert.Contains(work.Items, i => i.TargetPath == folder.FullPath && i.IsDirectory);
        Assert.DoesNotContain(work.Items, i => i.Id == "w3");
        Assert.Contains(work.Items.Single(i => i.Id == "g1").Children!, i => i.Id == "w3");

        var rule = Assert.Single(settings.Rules);
        Assert.Equal(design.Id, rule.TargetFenceId);
        Assert.Contains(design.Id, result.TouchedFenceIds);
        Assert.Contains("work", result.TouchedFenceIds);

        // 只改围栏结构：桌面上的文件与文件夹原封不动
        Assert.Equal(filesBefore, Directory.GetFileSystemEntries(_desktop, "*", SearchOption.AllDirectories));
        Assert.Equal("psd-bytes", File.ReadAllText(file.FullPath));
    }

    [Fact]
    public void Run_SkipsInvalidOperationsWithReasons_AndKeepsTheRest()
    {
        var settings = BuildSettings();
        var ok = Entry("ok.txt");
        var plan = new OrganizePlanInput
        {
            Operations =
            [
                Op("create_fence", key: "k", title: "新"),
                Op("create_fence", key: "k", title: "重复 key"),
                Op("add", item: "d:0000000000000000", to: "k"),
                Op("add", item: Ref(ok), to: "memo"),
                Op("add", item: "w1", to: "k"),
                Op("move", item: Ref(ok), to: "k"),
                Op("move", item: "nope", to: "k"),
                Op("add", item: Ref(ok), to: "missing"),
                Op("create_rule", title: "空规则", to: "k"),
                Op("create_rule", title: "指向子组", ext: ".txt", to: "g1"),
                Op("delete_fence", to: "work"),
                Op("add", item: Ref(ok), to: "k")
            ]
        };

        var result = OrganizePlanService.Run(settings, plan, [ok], Monitors, (t, b) => CreateIn(settings, t, b));

        Assert.Equal(1, result.Report.CreatedFences);
        Assert.Equal(1, result.Report.AddedItems);
        Assert.Equal(10, result.Report.Skipped);
        var reasons = result.Report.SkippedOperations!.ToDictionary(s => s.Index, s => s.Reason);
        Assert.Contains("重复", reasons[1]);
        Assert.Contains("找不到", reasons[2]);
        Assert.Contains("自定义围栏", reasons[3]);
        Assert.Contains("move", reasons[4]);
        Assert.Contains("add", reasons[5]);
        Assert.Contains("不支持", reasons[10]);
        Assert.Contains(settings.Fences, f => f.Id == "work"); // 没有删除围栏的操作
    }

    [Fact]
    public void Run_SkipsItemsAlreadyFenced_SoReapplyingAddsNothing()
    {
        var settings = BuildSettings();
        var e = Entry("a.txt");
        var plan = new OrganizePlanInput { Operations = [Op("add", item: Ref(e), to: "work"), Op("add", item: Ref(e), to: "work")] };

        var first = OrganizePlanService.Run(settings, plan, [e], Monitors, (t, b) => CreateIn(settings, t, b));
        var second = OrganizePlanService.Run(settings, plan, [e], Monitors, (t, b) => CreateIn(settings, t, b));

        Assert.Equal(1, first.Report.AddedItems);
        Assert.Equal(1, first.Report.Skipped);
        Assert.Equal(0, second.Report.AddedItems);
        Assert.False(OrganizePlanService.HasEffect(second.Report));
    }

    [Fact]
    public void Run_EnforcesGroupDepthAndSelfNesting()
    {
        var settings = BuildSettings();
        var ops = new List<OrganizeOperationInput>();
        string parent = "work";
        for (int i = 1; i <= FenceItemHelper.MaxGroupDepth + 1; i++)
        {
            ops.Add(Op("create_group", key: $"g{i}x", @in: parent, title: $"层{i}"));
            parent = $"g{i}x";
        }
        ops.Add(Op("move", item: "g1", to: "g1"));

        var result = OrganizePlanService.Run(settings, new OrganizePlanInput { Operations = ops }, [], Monitors, (t, b) => CreateIn(settings, t, b));

        Assert.Equal(FenceItemHelper.MaxGroupDepth, result.Report.CreatedGroups);
        Assert.Equal(2, result.Report.Skipped);
    }

    [Fact]
    public void Run_CapsNewFences()
    {
        var settings = BuildSettings();
        var ops = Enumerable.Range(0, OrganizePlanService.MaxNewFences + 2)
            .Select(i => Op("create_fence", key: $"f{i}", title: $"围栏{i}")).ToList();

        var result = OrganizePlanService.Run(settings, new OrganizePlanInput { Operations = ops }, [], Monitors, (t, b) => CreateIn(settings, t, b));

        Assert.Equal(OrganizePlanService.MaxNewFences, result.Report.CreatedFences);
        Assert.Equal(2, result.Report.Skipped);
        Assert.NotNull(OrganizePlanService.ValidateShape(new OrganizePlanInput { Operations = [] }));
        Assert.NotNull(OrganizePlanService.ValidateShape(new OrganizePlanInput
        {
            Operations = Enumerable.Range(0, OrganizePlanService.MaxOperations + 1).Select(_ => Op("add")).ToList()
        }));
    }

    [Fact]
    public void Undo_RestoresOriginalStructureExactly()
    {
        var settings = BuildSettings();
        var e1 = Entry("x.txt");
        var e2 = Entry("y.txt");
        string before = Snapshot(settings);

        var plan = new OrganizePlanInput
        {
            Operations =
            [
                Op("create_fence", key: "n", title: "新围栏"),
                Op("create_group", key: "ng", @in: "work", title: "新子组"),
                Op("add", item: Ref(e1), to: "n"),
                Op("add", item: Ref(e2), to: "ng"),
                Op("move", item: "w2", to: "n"),
                Op("move", item: "w1", to: "ng"),
                Op("create_rule", title: "文本", ext: ".txt", to: "n")
            ]
        };
        var run = OrganizePlanService.Run(settings, plan, [e1, e2], Monitors, (t, b) => CreateIn(settings, t, b));
        Assert.Equal(0, run.Report.Skipped);

        var undo = OrganizePlanService.Undo(settings, run.UndoLog, id => settings.Fences.RemoveAll(f => f.Id == id));

        Assert.Empty(undo.Notes);
        Assert.Equal(before, Snapshot(settings));
    }

    [Fact]
    public void Undo_KeepsFencesTheUserFilledAfterwards()
    {
        var settings = BuildSettings();
        var e = Entry("x.txt");
        var run = OrganizePlanService.Run(settings,
            new OrganizePlanInput { Operations = [Op("create_fence", key: "n", title: "新围栏"), Op("add", item: Ref(e), to: "n")] },
            [e], Monitors, (t, b) => CreateIn(settings, t, b));

        var created = settings.Fences.Single(f => f.Title == "新围栏");
        created.Items.Add(new FenceItem { DisplayName = "用户后来拖进来的", TargetPath = @"C:\x\later.txt" });

        var undo = OrganizePlanService.Undo(settings, run.UndoLog, id => settings.Fences.RemoveAll(f => f.Id == id));

        Assert.Contains(settings.Fences, f => f.Id == created.Id);
        var remaining = Assert.Single(created.Items);
        Assert.Equal("用户后来拖进来的", remaining.DisplayName);
        Assert.Contains(undo.Notes, n => n.Contains("新围栏"));
    }

    [Fact]
    public void Undo_DoesNotOverrideManualMovesMadeAfterwards()
    {
        var settings = BuildSettings();
        var run = OrganizePlanService.Run(settings,
            new OrganizePlanInput { Operations = [Op("move", item: "w1", to: "g1"), Op("move", item: "w3", to: "g1")] },
            [], Monitors, (t, b) => CreateIn(settings, t, b));

        // 用户随后手动把 w1 拖回了根目录末尾
        var work = settings.Fences.Single(f => f.Id == "work");
        var g1 = work.Items.Single(i => i.Id == "g1");
        var w1 = g1.Children!.Single(i => i.Id == "w1");
        g1.Children!.Remove(w1);
        work.Items.Add(w1);

        var undo = OrganizePlanService.Undo(settings, run.UndoLog, _ => { });

        Assert.Equal(["g1", "w3", "w1"], work.Items.Select(i => i.Id));
        Assert.DoesNotContain(g1.Children!, i => i.Id == "w3");
        Assert.Contains(undo.Notes, n => n.Contains("周报.docx"));
    }

    private static AppSettings BuildPlacedSettings()
    {
        var settings = BuildSettings();
        foreach (var (fence, i) in settings.Fences.Select((f, i) => (f, i)))
        {
            fence.Left = 100 + i * 500; fence.Top = 100; fence.Width = 368; fence.Height = 256;
        }
        return settings;
    }

    [Fact]
    public void Place_MovesFenceOntoTheRightScreen_ClampsInside_AndUndoRestores()
    {
        var settings = BuildPlacedSettings();
        string before = Snapshot(settings);

        var run = OrganizePlanService.Run(settings,
            new OrganizePlanInput { Operations = [Op("place")] }, [], Monitors, (t, b) => CreateIn(settings, t, b));
        Assert.Equal(1, run.Report.Skipped); // 没给目标

        var plan = new OrganizePlanInput
        {
            Operations = [new OrganizeOperationInput { Op = "place", Fence = "work", Left = 3100, Top = 50, Width = 400, Height = 300 }]
        };
        run = OrganizePlanService.Run(settings, plan, [], Monitors, (t, b) => CreateIn(settings, t, b));

        var work = settings.Fences.Single(f => f.Id == "work");
        Assert.Equal((2800d, 50d, 400d, 300d), (work.Left, work.Top, work.Width, work.Height));
        Assert.Equal(1, run.Report.PlacedFences);
        Assert.Contains("work", run.PlacedFenceIds);
        Assert.Contains(run.Report.Changes!, c => c.Contains("第 2 块屏") && c.Contains("已收进屏幕内"));
        Assert.Equal("调整 1 个围栏的位置", OrganizePlanService.DescribeCounts(run.Report));

        var undo = OrganizePlanService.Undo(settings, run.UndoLog, _ => { });
        Assert.Contains("work", undo.PlacedFenceIds);
        Assert.Equal(before, Snapshot(settings));
    }

    [Fact]
    public void CreateFence_WithPosition_IsPlaced_AndNeedsBothLeftAndTop()
    {
        var settings = BuildPlacedSettings();
        var plan = new OrganizePlanInput
        {
            Operations =
            [
                new OrganizeOperationInput { Op = "create_fence", Key = "a", Title = "副屏项目", Left = 1950, Top = 20, Width = 300, Height = 90 },
                new OrganizeOperationInput { Op = "create_fence", Key = "b", Title = "缺 top", Left = 10 },
                new OrganizeOperationInput { Op = "create_fence", Key = "c", Title = "自动排开" }
            ]
        };
        var run = OrganizePlanService.Run(settings, plan, [], Monitors, (t, b) => CreateIn(settings, t, b));

        var a = settings.Fences.Single(f => f.Title == "副屏项目");
        Assert.Equal((1950d, 20d, 300d, FenceLayoutEngine.DefaultMinHeight), (a.Left, a.Top, a.Width, a.Height));
        Assert.Contains(a.Id, run.PlacedFenceIds);
        Assert.DoesNotContain(settings.Fences.Single(f => f.Title == "自动排开").Id, run.PlacedFenceIds);
        Assert.Contains("left 和 top", Assert.Single(run.Report.SkippedOperations!).Reason);
        Assert.Empty(run.UndoLog.PlacedFences); // 新围栏撤销时直接删除，不需要记录原位置
        Assert.Equal(0, run.Report.PlacedFences); // 新建时指定位置算“新建”，不算“调整位置”
    }

    [Fact]
    public void Place_RejectsLockedAndDockedFences_AndWarnsAboutOverlap()
    {
        var settings = BuildPlacedSettings();
        settings.Fences.Single(f => f.Id == "work").IsLocked = true;
        settings.Fences.Add(new FenceData { Id = "dock", Title = "贴边", Kind = FenceKind.Custom, DockEdge = FenceDockEdge.Left });

        var run = OrganizePlanService.Run(settings, new OrganizePlanInput
        {
            Operations =
            [
                new OrganizeOperationInput { Op = "place", Fence = "work", Left = 10 },
                new OrganizeOperationInput { Op = "place", Fence = "dock", Left = 10 },
                new OrganizeOperationInput { Op = "place", Fence = "memo", Left = 120, Top = 120 }
            ]
        }, [], Monitors, (t, b) => CreateIn(settings, t, b));

        var reasons = run.Report.SkippedOperations!.Select(s => s.Reason).ToList();
        Assert.Contains(reasons, r => r.Contains("锁定"));
        Assert.Contains(reasons, r => r.Contains("贴边"));
        Assert.Equal(1, run.Report.PlacedFences); // 备忘录围栏也可以摆放
        Assert.Contains(run.Report.Notes!, n => n.Contains("便签") && n.Contains("工作") && n.Contains("重叠"));

        settings.LockAllFences = true;
        var locked = OrganizePlanService.Run(settings, new OrganizePlanInput
        {
            Operations = [new OrganizeOperationInput { Op = "place", Fence = "memo", Left = 900, Top = 500 }]
        }, [], Monitors, (t, b) => CreateIn(settings, t, b));
        Assert.Contains("锁定", Assert.Single(locked.Report.SkippedOperations!).Reason);
    }

    [Fact]
    public void Undo_KeepsFencePositionsTheUserChangedAfterwards()
    {
        var settings = BuildPlacedSettings();
        settings.Fences.Single(f => f.Id == "work").Width = 326.4;
        var run = OrganizePlanService.Run(settings, new OrganizePlanInput
        {
            Operations = [new OrganizeOperationInput { Op = "place", Fence = "work", Left = 800, Top = 400 }]
        }, [], Monitors, (t, b) => CreateIn(settings, t, b));

        var work = settings.Fences.Single(f => f.Id == "work");
        Assert.Equal(326.4, work.Width); // 没要求改宽度：不被取整
        work.Left = 1000; // 用户之后自己拖了一下

        var undo = OrganizePlanService.Undo(settings, run.UndoLog, _ => { });
        Assert.Equal(1000, work.Left);
        Assert.Empty(undo.PlacedFenceIds);
        Assert.Contains(undo.Notes, n => n.Contains("工作"));
    }

    [Fact]
    public void FitToMonitors_ShrinksOversizedAndKeepsMinimumSize()
    {
        var huge = OrganizePlanService.FitToMonitors(new Rect(-500, -500, 5000, 5000), Monitors);
        Assert.Equal(new Rect(0, 0, 1920, 1040), huge);

        var tiny = OrganizePlanService.FitToMonitors(new Rect(10, 10, 5, 5), Monitors);
        Assert.Equal(new Rect(10, 10, FenceLayoutEngine.DefaultMinWidth, FenceLayoutEngine.DefaultMinHeight), tiny);

        Assert.Equal(new Rect(10, 10, 300, 200), OrganizePlanService.FitToMonitors(new Rect(10.4, 9.6, 300, 200), []));
    }

    [Fact]
    public void ListDisplays_ReportsScreensAndWhichFencesAreOnThem()
    {
        var settings = BuildPlacedSettings();
        settings.Fences.Single(f => f.Id == "memo").Left = 2500;
        var displays = new List<DeskCorral.Native.DisplayInfo>
        {
            new(1, true, 2880, 1800, 150, new Rect(0, 0, 1920, 1200), new Rect(0, 0, 1920, 1152)),
            new(2, false, 1920, 1080, 100, new Rect(1920, 0, 1280, 720), new Rect(1920, 0, 1280, 720))
        };

        var resp = FenceInventoryService.ListDisplays(settings, displays);

        Assert.True(resp.Ok);
        Assert.Equal("2880x1800", resp.Displays![0].Resolution);
        Assert.Equal(1152, resp.Displays[0].WorkArea.Height);
        Assert.Equal(["work"], resp.Displays[0].Fences.Select(f => f.Id));
        Assert.Equal(["memo"], resp.Displays[1].Fences.Select(f => f.Id));
        Assert.False(FenceInventoryService.IsInventoryOp("display.list")); // 只由运行中的主程序提供
        Assert.True(FenceInventoryService.IsDisplayListOp("display.list"));
    }

    [Fact]
    public async Task McpServer_MapsDisplayListAndPlacementNumbers()
    {
        var captured = new List<IpcCommandRequest>();
        string input = string.Join('\n',
        [
            """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"display_list"}}""",
            """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"desktop_plan_organize","arguments":{"summary":"摆放","operations":[{"op":"place","fence":"work","left":10.5,"top":20,"width":400,"height":300}]}}}"""
        ]) + "\n";
        using var reader = new StringReader(input);
        using var ms = new MemoryStream();
        using var writer = new StreamWriter(ms, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };

        await McpStdioServer.RunAsync(reader, writer, req =>
        {
            captured.Add(req);
            return new IpcCommandResponse { Ok = true };
        });

        Assert.Equal("display.list", captured[0].Op);
        var place = Assert.Single(captured[1].Plan!.Operations!);
        Assert.Equal(("work", 10.5, 20d, 400d, 300d), (place.Fence, place.Left!.Value, place.Top!.Value, place.Width!.Value, place.Height!.Value));
    }

    [Fact]
    public void Style_AppliesPresetOrHex_DerivesHeader_AndUndoRestores()
    {
        var settings = BuildPlacedSettings();
        settings.Fences.Add(new FenceData { Id = "clock", Title = "时钟", Kind = FenceKind.Clock, ClockPureBlackCard = true });
        string before = Snapshot(settings);

        var run = OrganizePlanService.Run(settings, new OrganizePlanInput
        {
            Operations =
            [
                new OrganizeOperationInput { Op = "style", Fence = "work", Preset = "frost-white", Opacity = 0.68 },
                new OrganizeOperationInput { Op = "style", Fence = "memo", TintColor = "2e333d" },
                new OrganizeOperationInput { Op = "style", Fence = "clock", TintColor = "#101820", HeaderColor = "#203040" }
            ]
        }, [], Monitors, (t, b) => CreateIn(settings, t, b));

        Assert.Equal(0, run.Report.Skipped);
        Assert.Equal(3, run.Report.StyledFences);
        Assert.Equal("修改 3 个围栏的配色", OrganizePlanService.DescribeCounts(run.Report));
        var work = settings.Fences.Single(f => f.Id == "work");
        Assert.Equal(("#F5F7FA", "#EAEFF7", 0.68), (work.TintColor, work.HeaderColor, work.BackgroundOpacity));
        var memo = settings.Fences.Single(f => f.Id == "memo");
        Assert.Equal(("#2E333D", "#39404D"), (memo.TintColor, memo.HeaderColor)); // 命中石墨灰预设，标题栏用预设色
        var clock = settings.Fences.Single(f => f.Id == "clock");
        Assert.False(clock.ClockPureBlackCard);
        Assert.Equal("#203040", clock.HeaderColor);
        Assert.Equal(["clock", "memo", "work"], run.StyledFenceIds.Order());
        Assert.Contains(run.Report.Changes!, c => c.Contains("霜白玻璃") && c.Contains("68%"));

        var undo = OrganizePlanService.Undo(settings, run.UndoLog, _ => { });
        Assert.Empty(undo.Notes);
        Assert.Equal(3, undo.StyledFenceIds.Count);
        Assert.Equal(before, Snapshot(settings));
    }

    [Fact]
    public void Style_RejectsBadInput_AndKeepsColorsTheUserChangedAfterwards()
    {
        var settings = BuildPlacedSettings();
        var bad = OrganizePlanService.Run(settings, new OrganizePlanInput
        {
            Operations =
            [
                new OrganizeOperationInput { Op = "style", Fence = "work" },
                new OrganizeOperationInput { Op = "style", Fence = "work", Preset = "neon-pink" },
                new OrganizeOperationInput { Op = "style", Fence = "work", TintColor = "#12345" },
                new OrganizeOperationInput { Op = "style", Fence = "work", TintColor = "#80123456" },
                new OrganizeOperationInput { Op = "style", Fence = "work", Opacity = 68 },
                new OrganizeOperationInput { Op = "style", Fence = "nope", Opacity = 0.5 }
            ]
        }, [], Monitors, (t, b) => CreateIn(settings, t, b));
        Assert.Equal(6, bad.Report.Skipped);
        Assert.Contains("deep-ocean", bad.Report.SkippedOperations![1].Reason);
        Assert.Contains("0.10", bad.Report.SkippedOperations[4].Reason);

        var run = OrganizePlanService.Run(settings, new OrganizePlanInput
        {
            Operations = [new OrganizeOperationInput { Op = "style", Fence = "work", TintColor = "#203040" }]
        }, [], Monitors, (t, b) => CreateIn(settings, t, b));
        var work = settings.Fences.Single(f => f.Id == "work");
        Assert.Equal(OrganizePlanService.DeriveHeaderHex("#203040"), work.HeaderColor);
        Assert.NotEqual("#203040", work.HeaderColor);

        work.BackgroundOpacity = 0.2; // 用户之后自己调了透明度
        var undo = OrganizePlanService.Undo(settings, run.UndoLog, _ => { });
        Assert.Equal("#203040", work.TintColor);
        Assert.Contains(undo.Notes, n => n.Contains("配色"));
    }

    [Fact]
    public void FenceList_ReportsColors()
    {
        var resp = FenceInventoryService.Execute(BuildSettings(), new IpcCommandRequest { Op = "fence.listAll" }, () => []);
        var work = resp.FenceInfos!.Single(f => f.Id == "work");
        Assert.NotNull(work.TintColor);
        Assert.NotNull(work.HeaderColor);
        Assert.Equal(0.5, work.Opacity);
    }

    [Fact]
    public void GetPreferences_ReturnsNoteAndStatus()
    {
        var settings = BuildSettings();
        settings.AiOrganizePreferences = "按项目分";
        var resp = FenceInventoryService.Execute(settings, new IpcCommandRequest { Op = "organize.getPreferences" }, () => []);

        Assert.True(resp.Ok);
        Assert.Equal("按项目分", resp.Preferences);
        Assert.Contains("确认", resp.Message);

        settings.AllowAiOrganize = false;
        var off = FenceInventoryService.Execute(settings, new IpcCommandRequest { Op = "organize.getPreferences" }, () => []);
        Assert.Contains("关闭", off.Message);
    }

    [Fact]
    public async Task McpServer_MapsOrganizeTools()
    {
        var captured = new List<IpcCommandRequest>();
        string input = string.Join('\n',
        [
            """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"desktop_plan_organize","arguments":{"summary":"按项目","operations":[{"op":"create_fence","key":"p","title":"项目"},{"op":"add","item":"d:abc","to":"p"},{"op":"create_rule","title":"图","extensions":".png","nameContains":"截图","to":"p"}]}}}""",
            """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"desktop_apply_plan","arguments":{"planId":"abc123"}}}""",
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"desktop_undo_organize","arguments":{}}}""",
            """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"organize_get_preferences"}}""",
            """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"organize_set_preferences","arguments":{"text":"按项目分"}}}""",
            """{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"desktop_plan_organize","arguments":{"operations":"oops"}}}"""
        ]) + "\n";

        using var reader = new StringReader(input);
        using var ms = new MemoryStream();
        using var writer = new StreamWriter(ms, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };

        await McpStdioServer.RunAsync(reader, writer, req =>
        {
            captured.Add(req);
            return new IpcCommandResponse { Ok = true };
        });

        Assert.Equal(["organize.plan", "organize.apply", "organize.undo", "organize.getpreferences", "organize.setpreferences"],
            captured.Select(c => c.Op));
        var plan = captured[0].Plan!;
        Assert.Equal("按项目", plan.Summary);
        Assert.Equal(3, plan.Operations!.Count);
        Assert.Equal("d:abc", plan.Operations[1].Item);
        Assert.Equal(".png", plan.Operations[2].Extensions);
        Assert.Equal("截图", plan.Operations[2].NameContains);
        Assert.Equal("abc123", captured[1].PlanId);
        Assert.Null(captured[2].UndoId);
        Assert.Equal("按项目分", captured[4].Text);

        string[] lines = Encoding.UTF8.GetString(ms.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains("operations", lines[5]);
        Assert.Contains("\"isError\":true", lines[5]);
    }

    [Fact]
    public void OrganizeOps_AreRecognizedForRoutingAndScanning()
    {
        Assert.True(OrganizePlanService.IsOrganizeOp("organize.plan"));
        Assert.True(OrganizePlanService.IsOrganizeOp("Organize.Apply"));
        Assert.True(OrganizePlanService.IsOrganizeOp("organize.setPreferences"));
        Assert.False(OrganizePlanService.IsOrganizeOp("organize.getPreferences")); // 只读，走清单服务
        Assert.True(FenceInventoryService.IsInventoryOp("organize.getPreferences"));
        Assert.True(OrganizePlanService.NeedsDesktopScan("organize.plan"));
        Assert.False(OrganizePlanService.NeedsDesktopScan("organize.undo"));
    }
}
