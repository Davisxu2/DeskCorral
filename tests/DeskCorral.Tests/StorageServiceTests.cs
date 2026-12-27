using System.IO;
using DeskCorral.Models;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class StorageServiceTests : IDisposable
{
    private readonly string _tempDir;

    public StorageServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DeskCorralStorageTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsFencesAndRules()
    {
        string configPath = Path.Combine(_tempDir, "config.json");
        using var storage = new StorageService(configPath);

        var settings = new AppSettings
        {
            EnableDoubleClickQuickHide = false,
            QuickHideIncludesDesktopIcons = true,
            HideNativeDesktopIconsWhileRunning = true,
            EnableDesktopContextMenu = false,
            GridSize = 24,
            DefaultTintColor = "#DCEBFF",
            DefaultHeaderColor = "#C8DFFA",
            DefaultBackgroundOpacity = 0.50,
            Fences =
            [
                new FenceData
                {
                    Id = "f1",
                    Title = "工作区",
                    Kind = FenceKind.Custom,
                    IsRolledUp = true,
                    Items = [new FenceItem { DisplayName = "README", TargetPath = @"C:\README.md" }]
                }
            ],
            Rules = [new AutoRule { Name = "Markdown", Extensions = ".md", TargetFenceId = "f1" }]
        };

        storage.SaveNow(settings);
        var loaded = storage.Load();

        Assert.False(loaded.EnableDoubleClickQuickHide);
        Assert.True(loaded.QuickHideIncludesDesktopIcons);
        Assert.True(loaded.HideNativeDesktopIconsWhileRunning);
        Assert.False(loaded.EnableDesktopContextMenu);
        Assert.Equal(24, loaded.GridSize);
        Assert.Equal("#DCEBFF", loaded.DefaultTintColor);
        Assert.Equal("#C8DFFA", loaded.DefaultHeaderColor);
        Assert.Equal(0.50, loaded.DefaultBackgroundOpacity);
        Assert.Single(loaded.Fences);
        Assert.Equal("工作区", loaded.Fences[0].Title);
        Assert.True(loaded.Fences[0].IsRolledUp);
        Assert.Single(loaded.Fences[0].Items);
        Assert.Single(loaded.Rules);
    }

    [Fact]
    public void Load_RecoversGracefullyFromCorruptedJson()
    {
        string configPath = Path.Combine(_tempDir, "broken.json");
        File.WriteAllText(configPath, "{ invalid json !!!");

        using var storage = new StorageService(configPath);
        var loaded = storage.Load();

        Assert.NotEmpty(loaded.Fences);
        Assert.Contains(Directory.GetFiles(_tempDir), f => f.Contains("broken.json.bak."));
    }

    [Fact]
    public void SaveAndLoad_RoundTripsClockAndMemoFences()
    {
        string configPath = Path.Combine(_tempDir, "widgets.json");
        using var storage = new StorageService(configPath);

        var settings = new AppSettings
        {
            Fences =
            [
                new FenceData
                {
                    Id = "clock-1",
                    Title = "桌面时钟",
                    Kind = FenceKind.Clock,
                    ClockUse24Hour = false,
                    ClockShowSeconds = false,
                    ClockShowLunarDate = true,
                    ClockPureBlackCard = false
                },
                new FenceData
                {
                    Id = "memo-1",
                    Title = "今日待办",
                    Kind = FenceKind.Memo,
                    MemoMode = MemoMode.Checklist,
                    MemoText = "草稿内容",
                    MemoFontSize = 15.5,
                    MemoAutoSortCompletedToBottom = false,
                    MemoHideCompleted = true,
                    MemoUpdatedAtUtc = new DateTime(2026, 12, 1, 8, 30, 0, DateTimeKind.Utc),
                    MemoChecklist =
                    [
                        new MemoChecklistItem { Id = "todo-1", Text = "完成时钟组件", IsCompleted = true, IsPinned = false, Priority = MemoPriority.Medium, DueDate = "2026-12-05" },
                        new MemoChecklistItem { Id = "todo-2", Text = "补充备忘录测试", IsCompleted = false, IsPinned = true, Priority = MemoPriority.High, DueDate = "invalid-date" }
                    ]
                }
            ]
        };

        storage.SaveNow(settings);
        var loaded = storage.Load();

        Assert.Equal(2, loaded.Fences.Count);

        var clock = Assert.Single(loaded.Fences, f => f.Id == "clock-1");
        Assert.Equal(FenceKind.Clock, clock.Kind);
        Assert.False(clock.ClockUse24Hour);
        Assert.False(clock.ClockShowSeconds);
        Assert.True(clock.ClockShowLunarDate);
        Assert.False(clock.ClockPureBlackCard);

        var memo = Assert.Single(loaded.Fences, f => f.Id == "memo-1");
        Assert.Equal(FenceKind.Memo, memo.Kind);
        Assert.Equal(MemoMode.Checklist, memo.MemoMode);
        Assert.Equal(15.5, memo.MemoFontSize);
        Assert.False(memo.MemoAutoSortCompletedToBottom);
        Assert.True(memo.MemoHideCompleted);
        Assert.NotNull(memo.MemoUpdatedAtUtc);
        Assert.Equal(2, memo.MemoChecklist.Count);
        Assert.True(memo.MemoChecklist[0].IsCompleted);
        Assert.Equal("完成时钟组件", memo.MemoChecklist[0].Text);
        Assert.Equal(MemoPriority.Medium, memo.MemoChecklist[0].Priority);
        Assert.Equal("2026-12-05", memo.MemoChecklist[0].DueDate);
        Assert.True(memo.MemoChecklist[1].IsPinned);
        Assert.Equal(MemoPriority.High, memo.MemoChecklist[1].Priority);
        Assert.Null(memo.MemoChecklist[1].DueDate);
    }

    [Fact]
    public void ScheduleSave_FlushesSourceGeneratedUtf8SnapshotOnDispose()
    {
        string configPath = Path.Combine(_tempDir, "debounced.json");
        var settings = new AppSettings
        {
            BackdropMode = FenceBackdropMode.TransparentToBlurOnHover,
            Fences = [new FenceData { Id = "f-debounce", Title = "防抖测试", Kind = FenceKind.Memo, MemoText = "hello" }]
        };

        using (var storage = new StorageService(configPath))
        {
            storage.ScheduleSave(settings);
            // 模拟提交快照后 UI 线程继续修改集合，验证不会干扰已拍摄快照的持久化
            settings.Fences.Add(new FenceData { Id = "f-later", Title = "后续新增" });
        }

        using var reader = new StorageService(configPath);
        var loaded = reader.Load();
        Assert.Equal(FenceBackdropMode.TransparentToBlurOnHover, loaded.BackdropMode);
        Assert.Single(loaded.Fences);
        Assert.Equal("f-debounce", loaded.Fences[0].Id);
        Assert.Equal("hello", loaded.Fences[0].MemoText);
    }

    [Fact]
    public void LoadAndImport_SupportUtf8BomConfigFiles()
    {
        string configPath = Path.Combine(_tempDir, "bom-config.json");
        const string json = """{"schemaVersion":1,"gridSize":20,"enableAcrylicBackdrop":false,"fences":[{"id":"bom-1","title":"BOM测试","kind":"Custom"}]}""";
        var utf8WithBom = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        File.WriteAllText(configPath, json, utf8WithBom);

        using var storage = new StorageService(configPath);
        var loaded = storage.Load();
        Assert.Equal(20, loaded.GridSize);
        Assert.Equal(FenceBackdropMode.SolidTranslucent, loaded.BackdropMode);
        Assert.Single(loaded.Fences);
        Assert.Equal("bom-1", loaded.Fences[0].Id);

        var imported = storage.ImportFrom(configPath);
        Assert.NotNull(imported);
        Assert.Equal(20, imported.GridSize);
        Assert.Single(imported.Fences);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsProductivityPrivacyAndMultiMonitorSnapshots()
    {
        string configPath = Path.Combine(_tempDir, "market-features.json");
        using var storage = new StorageService(configPath);

        var settings = new AppSettings
        {
            EnablePeekHotkey = true,
            PeekHotkey = "Alt+Space",
            EnableQuickSearchHotkey = true,
            QuickSearchHotkey = "Ctrl+Alt+F",
            PrivacyModeEnabled = true,
            PrivacyRevealOnHover = false,
            SingleClickToOpen = true,
            AutoAdaptDisplayChanges = true,
            Fences =
            [
                new FenceData
                {
                    Id = "f-main",
                    Title = "主工作台",
                    Kind = FenceKind.Custom,
                    SortMode = FenceSortMode.ModifiedDate,
                    SortDescending = true,
                    PortalShowHiddenFiles = true
                }
            ],
            LayoutSnapshots =
            [
                new LayoutSnapshot
                {
                    Id = "snap-1",
                    Name = "双屏开发",
                    DisplaySignature = "1920x1040@0,0|2560x1400@1920,0",
                    Fences =
                    [
                        new FenceBoundsSnapshot
                        {
                            FenceId = "f-main",
                            Left = 100,
                            Top = 80,
                            Width = 420,
                            Height = 300,
                            IsRolledUp = true
                        }
                    ]
                }
            ],
            DisplayLayouts = new Dictionary<string, List<FenceBoundsSnapshot>>(StringComparer.Ordinal)
            {
                ["1920x1040@0,0"] =
                [
                    new FenceBoundsSnapshot { FenceId = "f-main", Left = 24, Top = 24, Width = 360, Height = 240 }
                ]
            }
        };

        storage.SaveNow(settings);
        var loaded = storage.Load();

        Assert.True(loaded.EnablePeekHotkey);
        Assert.Equal("Alt+Space", loaded.PeekHotkey);
        Assert.True(loaded.EnableQuickSearchHotkey);
        Assert.Equal("Ctrl+Alt+F", loaded.QuickSearchHotkey);
        Assert.True(loaded.PrivacyModeEnabled);
        Assert.False(loaded.PrivacyRevealOnHover);
        Assert.True(loaded.SingleClickToOpen);
        Assert.True(loaded.AutoAdaptDisplayChanges);

        var fence = Assert.Single(loaded.Fences);
        Assert.Equal(FenceSortMode.ModifiedDate, fence.SortMode);
        Assert.True(fence.SortDescending);
        Assert.True(fence.PortalShowHiddenFiles);

        var snap = Assert.Single(loaded.LayoutSnapshots);
        Assert.Equal("双屏开发", snap.Name);
        Assert.Single(snap.Fences);
        Assert.True(snap.Fences[0].IsRolledUp);
        Assert.True(loaded.DisplayLayouts.ContainsKey("1920x1040@0,0"));
    }

    [Fact]
    public void SaveAndLoad_RoundTripsNestedVirtualSubGroups_AndSupportsLegacyItemsWithoutKind()
    {
        string configPath = Path.Combine(_tempDir, "subgroups.json");
        using var storage = new StorageService(configPath);

        var settings = new AppSettings
        {
            Fences =
            [
                new FenceData
                {
                    Id = "f-sub",
                    Title = "综合工具",
                    Kind = FenceKind.Custom,
                    Items =
                    [
                        new FenceItem
                        {
                            Id = "grp-1",
                            Kind = FenceItemKind.Group,
                            DisplayName = "设计套件",
                            Children =
                            [
                                new FenceItem { Id = "i-ps", DisplayName = "Photoshop", TargetPath = @"C:\Apps\ps.exe" },
                                new FenceItem { Id = "grp-empty", Kind = FenceItemKind.Group, DisplayName = "素材", Children = [] }
                            ]
                        },
                        new FenceItem { Id = "i-root", DisplayName = "记事本", TargetPath = @"C:\Windows\notepad.exe" }
                    ]
                }
            ]
        };

        storage.SaveNow(settings);
        var loaded = storage.Load();

        var fence = Assert.Single(loaded.Fences);
        Assert.Equal(2, fence.Items.Count);
        var grp = fence.Items[0];
        Assert.True(grp.IsGroup);
        Assert.Equal("设计套件", grp.DisplayName);
        Assert.NotNull(grp.Children);
        Assert.Equal(2, grp.Children!.Count);
        Assert.Equal("Photoshop", grp.Children[0].DisplayName);
        Assert.True(grp.Children[1].IsGroup);
        Assert.Empty(grp.Children[1].Children!);

        // 验证旧版无 kind/children 字段的 JSON 默认反序列化为普通条目
        string legacyPath = Path.Combine(_tempDir, "legacy.json");
        File.WriteAllText(legacyPath, """{"schemaVersion":2,"fences":[{"id":"f-old","title":"旧围栏","kind":"Custom","items":[{"id":"x1","displayName":"OldFile","targetPath":"C:\\old.txt","isDirectory":false}]}]}""");
        using var legacyStorage = new StorageService(legacyPath);
        var legacyLoaded = legacyStorage.Load();
        var legacyItem = Assert.Single(legacyLoaded.Fences[0].Items);
        Assert.False(legacyItem.IsGroup);
        Assert.Null(legacyItem.Children);
        Assert.Equal("OldFile", legacyItem.DisplayName);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsAlwaysGaussianBlurBackdropMode()
    {
        string configPath = Path.Combine(_tempDir, "gaussian-backdrop.json");
        using var storage = new StorageService(configPath);

        var settings = new AppSettings
        {
            BackdropMode = FenceBackdropMode.AlwaysGaussianBlur,
            Fences = [new FenceData { Id = "f-blur", Title = "轻量磨砂" }]
        };

        storage.SaveNow(settings);
        var loaded = storage.Load();

        Assert.Equal(FenceBackdropMode.AlwaysGaussianBlur, loaded.BackdropMode);
    }

    [Fact]
    public async Task AutoSave_RetriesTheSameSnapshotWhenDestinationRecovers()
    {
        string path = Path.Combine(_tempDir, "config.json");
        Directory.CreateDirectory(path);
        using var storage = new StorageService(path);
        storage.ScheduleSave(new AppSettings { EnableAutoBackup = false, AiOrganizePreferences = "retry" });
        await WaitUntilAsync(() => File.Exists(path + ".tmp"));
        Directory.Delete(path);
        await WaitUntilAsync(() => File.Exists(path));
        Assert.Equal("retry", storage.Load().AiOrganizePreferences);
    }

    [Fact]
    public async Task AutoSave_PersistentFailureRaisesOneWarningAndRetainsLatestSnapshot()
    {
        string path = Path.Combine(_tempDir, "config.json");
        Directory.CreateDirectory(path);
        var warning = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        int reports = 0;
        using (var storage = new StorageService(path))
        {
            storage.AutoSaveFailed += ex =>
            {
                Interlocked.Increment(ref reports);
                warning.TrySetResult(ex);
            };
            var settings = new AppSettings { EnableAutoBackup = false, AiOrganizePreferences = "old" };
            storage.ScheduleSave(settings);
            await WaitUntilAsync(() => File.Exists(path + ".tmp"));
            // 持续编辑时，新的快照不能让写盘失败的提示一直推迟。
            for (int i = 0; i < 10 && !warning.Task.IsCompleted; i++)
            {
                settings.AiOrganizePreferences = "latest";
                storage.ScheduleSave(settings);
                await Task.WhenAny(warning.Task, Task.Delay(700));
            }
            Directory.Delete(path);
            Assert.True(warning.Task.IsCompletedSuccessfully);
            Assert.True(await warning.Task is IOException or UnauthorizedAccessException);
        }
        Assert.Equal(1, reports);
        Assert.Equal("latest", new ConfigFileStore(path).Load().AiOrganizePreferences);
    }

    private static async Task WaitUntilAsync(Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!ready()) await Task.Delay(15, timeout.Token);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
