using System.IO;
using DeskCorral.Models;
using DeskCorral.Services;

namespace DeskCorral.Tests;

/// <summary>用临时目录模拟几台电脑和网盘文件夹，覆盖文件损坏和各个中断点。</summary>
public sealed class TodoSyncServiceTests : IDisposable
{
    private const string ListId = "shared-list";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "DeskCorralTodoSyncTests_" + Guid.NewGuid().ToString("N"));
    private readonly string _cloudFolder;

    public TodoSyncServiceTests()
    {
        _cloudFolder = Path.Combine(_root, "cloud");
        Directory.CreateDirectory(_cloudFolder);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private enum Interruption { None, BeforeSavingTodos, AfterSavingTodos, WhileCleaningState, BeforeUpload }

    private sealed class Computer
    {
        private readonly string _cloudFolder;
        private readonly string _deviceName;
        private readonly string _configDirectory;
        private readonly ConfigFileStore _config;
        private TodoSyncService _service = null!;
        private FileStream? _lockedState;

        public Computer(string root, string cloudFolder, string deviceName, string? copiedFrom = null)
        {
            _cloudFolder = cloudFolder;
            _deviceName = deviceName;
            _configDirectory = Path.Combine(root, deviceName);
            Directory.CreateDirectory(_configDirectory);
            if (copiedFrom != null)
            {
                foreach (string file in Directory.GetFiles(Path.Combine(root, copiedFrom)))
                    File.Copy(file, Path.Combine(_configDirectory, Path.GetFileName(file)));
            }
            _config = new ConfigFileStore(Path.Combine(_configDirectory, "config.json"));
            if (copiedFrom == null)
            {
                _config.SaveNow(new AppSettings
                {
                    Fences = [new FenceData { Title = "今日待办", Kind = FenceKind.Memo, MemoMode = MemoMode.Checklist, TodoSyncLink = new TodoSyncLink { ListId = ListId } }]
                });
            }
            Restart();
        }

        public AppSettings Settings { get; private set; } = null!;
        public Interruption Interruption { get; set; }
        public bool BackupFails { get; set; }
        public int BackupCount { get; private set; }
        public string StatePath => Path.Combine(_configDirectory, TodoSyncStore.StateFileName);
        public FenceData Fence => Settings.Fences[0];
        public string[] Texts => Fence.MemoChecklist.Select(item => item.Text).ToArray();

        /// <summary>只从磁盘恢复，相当于断电后重新启动。</summary>
        public void Restart()
        {
            StopInterrupting();
            Settings = _config.Load();
            _service = new TodoSyncService(new TodoSyncStore(_configDirectory), _deviceName, Save, BackUp);
        }

        public void StopInterrupting()
        {
            Interruption = Interruption.None;
            _lockedState?.Dispose();
        }

        public void SaveConfig() => _config.SaveNow(Settings);

        public void TurnOffSync() => _service.TurnOff(Settings);

        public Task RunOnceAsync(Func<Task> synchronize) => _service.RunOnceAsync(synchronize);

        public void LinkAgain() => Fence.TodoSyncLink = new TodoSyncLink { ListId = ListId };

        /// <summary>相当于主程序没开时由 MCP 直接改 config.json。</summary>
        public void ChangeOffline(IpcCommandRequest request)
        {
            var settings = _config.Load();
            Assert.True(TodoCommandService.Execute(settings, request).Response.Ok);
            _config.SaveNow(settings);
        }

        public void Add(string text) => Fence.MemoChecklist.Add(new MemoChecklistItem { Text = text });
        public MemoChecklistItem Todo(string text) => Fence.MemoChecklist.Single(item => item.Text == text);

        public IReadOnlyList<string> Sync(Func<FenceData, bool>? isBeingEdited = null)
        {
            var folder = TodoSyncStore.ReadFolder(_cloudFolder);
            var changedFences = _service.MergeFolder(Settings, folder, isBeingEdited);
            if (Interruption != Interruption.BeforeUpload)
                _service.UploadIfChanged(_cloudFolder, folder);
            return changedFences;
        }

        private void Save(AppSettings settings)
        {
            if (Interruption == Interruption.BeforeSavingTodos) throw new IOException("模拟中断");
            _config.SaveNow(settings);
            if (Interruption == Interruption.WhileCleaningState)
                _lockedState = new FileStream(StatePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (Interruption == Interruption.AfterSavingTodos) throw new IOException("模拟中断");
        }

        private void BackUp(AppSettings settings)
        {
            if (BackupFails) throw new IOException("模拟备份失败");
            BackupCount++;
        }
    }

    private Computer CreateComputer(string name, string? copiedFrom = null) => new(_root, _cloudFolder, name, copiedFrom);

    private (Computer Office, Computer Home) ComputersSharing(params string[] texts)
    {
        var office = CreateComputer("office");
        var home = CreateComputer("home");
        foreach (string text in texts) office.Add(text);
        SyncAll(office, home);
        return (office, home);
    }

    private static void SyncAll(params Computer[] computers)
    {
        for (int round = 0; round < 2; round++)
            foreach (var computer in computers) computer.Sync();
    }

    private string CloudFileOf(string deviceName) => Path.Combine(_cloudFolder,
        TodoSyncStore.ReadFolder(_cloudFolder).Files.Last(file => file.Document.DeviceName == deviceName).FileName);

    private static string[] Sorted(IEnumerable<string> texts) => texts.Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public void AddCompleteAndDelete_ReachTheOtherComputer()
    {
        var (office, home) = ComputersSharing("交周报", "订会议室");
        Assert.Equal(["交周报", "订会议室"], home.Texts);

        office.Todo("交周报").IsCompleted = true;
        home.Fence.MemoChecklist.Remove(home.Todo("订会议室"));
        SyncAll(home, office);

        Assert.Equal(["交周报"], office.Texts);
        Assert.True(Assert.Single(home.Fence.MemoChecklist).IsCompleted);
    }

    [Fact]
    public void NothingChanged_WritesNoFiles()
    {
        var (office, home) = ComputersSharing("交周报");
        var before = Directory.GetFiles(_root, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.GetLastWriteTimeUtc);

        for (int i = 0; i < 10; i++) SyncAll(office, home);

        Assert.Equal(before, Directory.GetFiles(_root, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.GetLastWriteTimeUtc));
        Assert.Equal(["交周报"], home.Texts);
    }

    [Theory]
    [InlineData("half")]
    [InlineData("empty")]
    [InlineData("altered")]
    [InlineData("locked")]
    public void UnreadableFile_IsIgnoredWithoutRemovingTodos(string damage)
    {
        string[] texts = Enumerable.Range(1, 20).Select(number => $"待办{number}").ToArray();
        var (office, home) = ComputersSharing(texts);
        string officeFile = CloudFileOf("office");
        byte[] complete = File.ReadAllBytes(officeFile);
        using var lockedFile = damage == "locked"
            ? new FileStream(officeFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None)
            : null;
        if (damage == "half") File.WriteAllBytes(officeFile, complete[..(complete.Length / 2)]);
        if (damage == "empty") File.WriteAllBytes(officeFile, []);
        if (damage == "altered") File.WriteAllText(officeFile, File.ReadAllText(officeFile).Replace("shared-list", "shared-lisT"));

        Assert.Equal([Path.GetFileName(officeFile)], TodoSyncStore.ReadFolder(_cloudFolder).UnreadableFiles);
        home.Add("离线期间新增");
        home.Sync();
        Assert.Equal(21, home.Texts.Length);

        // 自己的文件无法读取时不能覆盖，待网盘下载完成再重试。
        Assert.Throws<TodoSyncException>(() => office.Sync());
        lockedFile?.Dispose();
        File.WriteAllBytes(officeFile, complete);
        SyncAll(office, home);
        Assert.Empty(TodoSyncStore.ReadFolder(_cloudFolder).UnreadableFiles);
        Assert.Equal(21, office.Texts.Length);
    }

    [Fact]
    public void NewerFormat_PausesWithoutTouchingAnything()
    {
        var (_, home) = ComputersSharing("交周报");
        string newerFile = Path.Combine(_cloudFolder, TodoSyncStore.FileNameFor("newer"));
        File.WriteAllText(newerFile, """{"formatVersion":2,"somethingNew":true}""");
        home.Add("本机照常新增");
        string homeFileBefore = File.ReadAllText(CloudFileOf("home"));

        Assert.Throws<TodoSyncException>(() => home.Sync());
        Assert.Equal(homeFileBefore, File.ReadAllText(CloudFileOf("home")));
        Assert.Equal(["交周报", "本机照常新增"], home.Texts);

        File.Delete(newerFile);
        home.Sync();
        Assert.NotEqual(homeFileBefore, File.ReadAllText(CloudFileOf("home")));
    }

    [Fact]
    public void ConflictCopyOfAFile_IsMergedAndKept()
    {
        var (office, home) = ComputersSharing("交周报");
        office.Add("只在副本里");
        office.Sync();
        string officeFile = CloudFileOf("office");
        string copy = officeFile.Replace(".json", " (冲突副本 2026-12-27).json");
        File.Move(officeFile, copy);

        home.Todo("交周报").Text = "交新版周报";
        home.Sync();

        Assert.Equal(["交新版周报", "只在副本里"], home.Texts);
        Assert.True(File.Exists(copy));
    }

    [Fact]
    public void MissingFolder_ThrowsAndIsNotCreated_ButDeletedFilesAreRestored()
    {
        var (office, home) = ComputersSharing("交周报");
        Directory.Delete(_cloudFolder, recursive: true);

        Assert.Throws<DirectoryNotFoundException>(() => office.Sync());
        Assert.False(Directory.Exists(_cloudFolder));
        Assert.Equal(["交周报"], office.Texts);

        Directory.CreateDirectory(_cloudFolder);
        SyncAll(office, home);
        Assert.Equal(2, Directory.GetFiles(_cloudFolder).Length);
        Assert.Equal(["交周报"], office.Texts);
        Assert.Equal(["交周报"], home.Texts);
    }

    /// <summary>
    /// 中断时本机既有自己的新增，又刚收到别人的新增、修改和删除；重启前对方又改了同一条。
    /// </summary>
    [Theory]
    [InlineData("BeforeSavingTodos")]
    [InlineData("AfterSavingTodos")]
    [InlineData("WhileCleaningState")]
    [InlineData("BeforeUpload")]
    public void InterruptedAnywhere_LosesNothingAndAddsNothing(string interruption)
    {
        var (office, home) = ComputersSharing("旧文字", "会被删除", "一直都在");
        office.Todo("旧文字").Text = "新文字";
        office.Fence.MemoChecklist.Remove(office.Todo("会被删除"));
        office.Add("办公室新增");
        office.Sync();
        home.Add("家里新增");
        home.Interruption = Enum.Parse<Interruption>(interruption);
        try { home.Sync(); } catch (IOException) { }

        // 对方在本机重启前又改了一次：把已收到的内容误记成本机修改就会多出冲突副本
        office.Todo("新文字").Text = "更新的文字";
        office.Todo("办公室新增").IsCompleted = true;
        office.Sync();
        home.Restart();
        if (interruption == "BeforeSavingTodos") home.Add("家里新增");
        SyncAll(home, office);

        Assert.Equal(Sorted(["更新的文字", "一直都在", "办公室新增", "家里新增"]), Sorted(home.Texts));
        Assert.Equal(Sorted(home.Texts), Sorted(office.Texts));
        Assert.True(home.Todo("办公室新增").IsCompleted);
    }

    [Fact]
    public void SaveFailsWhileRunning_KeepsTodosAsTheyWereAndRecoversNextTime()
    {
        var (office, home) = ComputersSharing("交周报");
        office.Add("办公室新增");
        office.Sync();
        home.Add("家里新增");
        home.Interruption = Interruption.BeforeSavingTodos;

        Assert.Throws<IOException>(() => home.Sync());
        Assert.Equal(["交周报", "家里新增"], home.Texts);

        home.StopInterrupting();
        home.Sync();
        Assert.Equal(["交周报", "家里新增", "办公室新增"], home.Texts);
    }

    [Fact]
    public void OfflineMcpChanges_AreSyncedAfterRestart()
    {
        var (office, home) = ComputersSharing("交周报", "订会议室", "买牛奶");
        home.ChangeOffline(new IpcCommandRequest { Op = "todo.add", Text = "MCP 新增" });
        home.ChangeOffline(new IpcCommandRequest { Op = "todo.complete", Text = "交周报" });
        home.ChangeOffline(new IpcCommandRequest { Op = "todo.delete", Text = "订会议室" });

        home.Restart();
        SyncAll(home, office);

        Assert.Equal(Sorted(["交周报", "买牛奶", "MCP 新增"]), Sorted(office.Texts));
        Assert.True(office.Todo("交周报").IsCompleted);
    }

    [Fact]
    public void FirstJoin_MatchesIdenticalTodosAndBacksUpOnce()
    {
        var office = CreateComputer("office");
        office.Add("交周报");
        office.Add("订会议室");
        office.Sync();
        var home = CreateComputer("home");
        home.Add("交周报");
        home.Add("买牛奶");

        SyncAll(home, office);

        Assert.Equal(["交周报", "买牛奶", "订会议室"], home.Texts);
        Assert.Equal(3, office.Texts.Length);
        Assert.Equal(1, home.BackupCount);
    }

    [Fact]
    public void FirstJoin_ThatOnlyAdoptsIds_StillUpdatesTheChecklist()
    {
        var office = CreateComputer("office");
        office.Add("交周报");
        office.Sync();
        var home = CreateComputer("home");
        home.Add("交周报");

        SyncAll(home, office);

        Assert.Equal(office.Fence.MemoChecklist[0].Id, home.Fence.MemoChecklist[0].Id);
        Assert.Equal(["交周报"], office.Texts);
    }

    [Fact]
    public void FirstJoin_IsCancelledWhenBackupFails()
    {
        var office = CreateComputer("office");
        office.Add("订会议室");
        office.Sync();
        var home = CreateComputer("home");
        home.Add("买牛奶");
        home.BackupFails = true;

        Assert.Throws<IOException>(() => home.Sync());

        Assert.Equal(["买牛奶"], home.Texts);
        Assert.False(File.Exists(home.StatePath));
        Assert.Single(Directory.GetFiles(_cloudFolder));
    }

    [Fact]
    public void FirstJoin_WaitsUntilEveryFileIsReadable()
    {
        var office = CreateComputer("office");
        office.Add("交周报");
        office.Sync();
        string officeFile = CloudFileOf("office");
        byte[] complete = File.ReadAllBytes(officeFile);
        File.WriteAllBytes(officeFile, complete[..100]);
        var home = CreateComputer("home");
        home.Add("交周报");

        home.Sync();
        Assert.Equal(0, home.BackupCount);

        File.WriteAllBytes(officeFile, complete);
        SyncAll(home, office);
        Assert.Equal(["交周报"], home.Texts);
        Assert.Equal(["交周报"], office.Texts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LostOrDamagedState_JoinsAgainWithANewDeviceId(bool damaged)
    {
        var (office, home) = ComputersSharing("交周报");
        if (damaged) File.WriteAllText(home.StatePath, "{");
        else File.Delete(home.StatePath);
        home.Restart();
        home.Todo("交周报").Text = "交周报和月报";

        SyncAll(home, office);

        Assert.Contains("交周报和月报", office.Texts.Select(text => text.Replace(TodoSyncMerger.ConflictSuffix, "")));
        Assert.Equal(Sorted(home.Texts), Sorted(office.Texts));
        Assert.Equal(2, home.BackupCount);
    }

    [Fact]
    public void ConfigCopiedToAnotherComputer_GetsItsOwnDeviceId()
    {
        var (office, home) = ComputersSharing("交周报");
        var laptop = CreateComputer("laptop", copiedFrom: "home");

        laptop.Add("随身新增");
        home.Add("家里新增");
        SyncAll(laptop, home, office);

        Assert.Equal(3, Directory.GetFiles(_cloudFolder).Length);
        Assert.Equal(Sorted(["交周报", "随身新增", "家里新增"]), Sorted(office.Texts));
        Assert.Equal(Sorted(office.Texts), Sorted(laptop.Texts));
        Assert.Equal(Sorted(office.Texts), Sorted(home.Texts));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StateRolledBack_DoesNotLoseNewChanges(bool ownFileAlsoDeleted)
    {
        var (office, home) = ComputersSharing("交周报");
        string configDirectory = Path.GetDirectoryName(home.StatePath)!;
        string snapshot = Path.Combine(_root, "snapshot");
        Directory.CreateDirectory(snapshot);
        foreach (string file in Directory.GetFiles(configDirectory)) File.Copy(file, Path.Combine(snapshot, Path.GetFileName(file)));
        home.Todo("交周报").Text = "第二版";
        SyncAll(home, office);
        home.Todo("第二版").Text = "第三版";
        SyncAll(home, office);

        // 系统还原：待办和同步记录一起回到旧版本
        if (ownFileAlsoDeleted) File.Delete(CloudFileOf("home"));
        foreach (string file in Directory.GetFiles(snapshot))
            File.Copy(file, Path.Combine(configDirectory, Path.GetFileName(file)), overwrite: true);
        home.Restart();
        home.Add("还原后新增");
        SyncAll(home, office);

        Assert.Contains("第三版", office.Texts.Select(text => text.Replace(TodoSyncMerger.ConflictSuffix, "")));
        Assert.Contains("还原后新增", office.Texts);
        Assert.Equal(Sorted(office.Texts), Sorted(home.Texts));
    }

    [Fact]
    public void RolledBackState_WaitsForUnreadableOwnFileBeforeRejoining()
    {
        var (office, home) = ComputersSharing("甲");
        byte[] previous = File.ReadAllBytes(home.StatePath);
        string config = Path.Combine(Path.GetDirectoryName(home.StatePath)!, "config.json");
        byte[] previousConfig = File.ReadAllBytes(config);
        home.Todo("甲").Text = "乙";
        home.Sync();
        File.WriteAllBytes(home.StatePath, previous);
        File.WriteAllBytes(config, previousConfig);
        home.Restart();
        home.Todo("甲").Text = "丙";
        string path = CloudFileOf("home");
        byte[] current = File.ReadAllBytes(path);
        File.WriteAllBytes(path, []);
        Assert.Throws<TodoSyncException>(() => home.Sync());
        Assert.Empty(File.ReadAllBytes(path));
        Assert.Equal(previous, File.ReadAllBytes(home.StatePath));
        File.WriteAllBytes(path, current);
        SyncAll(home, office);
        Assert.Equal(Sorted(["乙", "丙"]), Sorted(office.Texts.Select(text => text.Replace(TodoSyncMerger.ConflictSuffix, ""))));
    }

    [Fact]
    public void DeviceChange_SaveFailurePreservesOriginalRevisionAcrossRestart()
    {
        var (_, home) = ComputersSharing("甲");
        var laptop = CreateComputer("laptop", copiedFrom: "home");
        var store = new TodoSyncStore(Path.GetDirectoryName(laptop.StatePath)!);
        string before = TodoSyncStore.Serialize(store.LoadState(home.Settings.TodoSyncRevision)!);
        laptop.Interruption = Interruption.BeforeSavingTodos;
        Assert.Throws<IOException>(() => laptop.Sync());
        Assert.True(laptop.Fence.TodoSyncLink!.IsJoined);
        laptop.Restart();
        Assert.Equal(before, TodoSyncStore.Serialize(store.LoadState(laptop.Settings.TodoSyncRevision)!));
        laptop.Sync();
        Assert.Equal(["甲"], laptop.Texts);
    }

    [Fact]
    public void DuplicateLinkInsertedBeforeOriginal_CannotPublishDeletesOnTakeover()
    {
        var (office, home) = ComputersSharing("甲");
        home.Settings.Fences.Insert(0, new FenceData
        {
            Kind = FenceKind.Memo, MemoMode = MemoMode.Checklist,
            MemoChecklist = [new MemoChecklistItem { Text = "乙" }],
            TodoSyncLink = new TodoSyncLink { ListId = ListId }
        });
        home.Sync();
        Assert.False(home.Fence.TodoSyncLink!.IsJoined);
        office.Add("丙");
        office.Sync();
        home.Settings.Fences.RemoveAt(0);
        SyncAll(home, office);
        Assert.Equal(["甲", "丙"], office.Texts);
    }

    [Fact]
    public void CleaningStateFails_StillReportsTheChangedFence()
    {
        var (office, home) = ComputersSharing("交周报");
        office.Add("办公室新增");
        office.Sync();
        home.Interruption = Interruption.WhileCleaningState;

        Assert.Equal([home.Fence.Id], home.Sync());
        Assert.Equal(["交周报", "办公室新增"], home.Texts);

        home.StopInterrupting();
        home.Add("家里新增");
        SyncAll(home, office);
        Assert.Equal(["交周报", "办公室新增", "家里新增"], office.Texts);
    }

    [Theory]
    [InlineData("BeforeSavingTodos")]
    [InlineData("AfterSavingTodos")]
    [InlineData("WhileCleaningState")]
    [InlineData("BeforeUpload")]
    public void FirstJoinInterrupted_LosesNothingAndAddsNothing(string interruption)
    {
        var office = CreateComputer("office");
        office.Add("交周报");
        office.Add("订会议室");
        office.Sync();
        var home = CreateComputer("home");
        home.Add("交周报");
        home.Add("买牛奶");
        home.SaveConfig();
        home.Interruption = Enum.Parse<Interruption>(interruption);
        try { home.Sync(); } catch (IOException) { }

        home.Restart();
        SyncAll(home, office);

        Assert.Equal(Sorted(["交周报", "订会议室", "买牛奶"]), Sorted(home.Texts));
        Assert.Equal(Sorted(home.Texts), Sorted(office.Texts));
    }

    /// <summary>退出后本机待办随意增删，重新加入都不能删掉其他电脑的待办。</summary>
    [Theory]
    [InlineData("deleteMemo")]
    [InlineData("deleteMemoBetweenSyncs")]
    [InlineData("leaveList")]
    [InlineData("turnOff")]
    [InlineData("resetConfig")]
    [InlineData("oldVersionDroppedSyncSettings")]
    public void LeavingAndJoiningAgain_NeverDeletesTodosElsewhere(string wayOfLeaving)
    {
        var (office, home) = ComputersSharing("交周报", "订会议室", "买牛奶");
        bool syncsWhileAway = wayOfLeaving != "deleteMemoBetweenSyncs";
        switch (wayOfLeaving)
        {
            case "leaveList":
                home.Fence.TodoSyncLink = null;
                break;
            case "turnOff":
                home.TurnOffSync();
                break;
            case "resetConfig" or "oldVersionDroppedSyncSettings":
                if (wayOfLeaving == "resetConfig") home.Settings.Fences[0] = NewMemo();
                home.Fence.TodoSyncLink = null;
                home.Settings.TodoSyncRevision = null;
                home.SaveConfig();
                home.Restart();
                break;
            default:
                home.Settings.Fences[0] = NewMemo();
                break;
        }
        home.Fence.MemoChecklist.Clear();
        if (syncsWhileAway) SyncAll(home, office);
        Assert.Equal(3, office.Texts.Length);

        home.Add("回来后新增");
        home.LinkAgain();
        SyncAll(home, office);

        Assert.Equal(Sorted(["交周报", "订会议室", "买牛奶", "回来后新增"]), Sorted(office.Texts));
        Assert.Equal(Sorted(office.Texts), Sorted(home.Texts));
        Assert.Equal(2, home.BackupCount);

        static FenceData NewMemo() => new() { Title = "新便签", Kind = FenceKind.Memo, MemoMode = MemoMode.Checklist };
    }

    [Fact]
    public void SecondMemoTakingOverTheSameList_JoinsInsteadOfDeleting()
    {
        var (office, home) = ComputersSharing("交周报");
        home.Settings.Fences.Add(new FenceData
        {
            Title = "第二个便签",
            Kind = FenceKind.Memo,
            MemoMode = MemoMode.Checklist,
            MemoChecklist = [new MemoChecklistItem { Text = "买牛奶" }],
            TodoSyncLink = new TodoSyncLink { ListId = ListId }
        });
        home.Sync();
        home.Settings.Fences.RemoveAt(0);
        SyncAll(home, office);

        Assert.Equal(Sorted(["交周报", "买牛奶"]), Sorted(office.Texts));
    }

    [Fact]
    public void LeavingBeforeOthersReceivedTheLastChange_StillDeliversIt()
    {
        var (office, home) = ComputersSharing("交周报");
        home.Add("退出前新增");
        home.Sync();
        home.Fence.TodoSyncLink = null;
        home.Sync();

        office.Sync();

        Assert.Equal(["交周报", "退出前新增"], office.Texts);
    }

    [Fact]
    public void FenceBeingEdited_IsSkippedUntilEditingStops()
    {
        var (office, home) = ComputersSharing("交周报");
        office.Add("办公室新增");
        office.Sync();

        Assert.Empty(home.Sync(isBeingEdited: _ => true));
        Assert.Equal(["交周报"], home.Texts);
        Assert.Equal([home.Fence.Id], home.Sync());
        Assert.Equal(["交周报", "办公室新增"], home.Texts);
    }

    [Fact]
    public void SwitchToPlainAndBack_DoesNotPublishDeletesOrRelink()
    {
        var (office, home) = ComputersSharing("甲");
        home.Todo("甲").ReminderAt = "2026-12-28T09:00";
        MemoContentConverter.SwitchToPlainText(home.Fence);
        Assert.Null(home.Fence.TodoSyncLink);
        Assert.Empty(TodoCommandService.CollectDueReminders(home.Settings, new DateTime(2026, 12, 29)));
        home.Fence.MemoMode = MemoMode.Checklist;
        home.Fence.MemoChecklist = MemoContentConverter.TextToChecklist("乙");
        home.SaveConfig();
        home.Restart();
        SyncAll(home, office);
        Assert.Equal(["甲"], office.Texts);
        Assert.Equal(["乙"], home.Texts);
    }

    [Fact]
    public async Task TimerDuringStartup_WaitsForPendingReadBeforeCheckingReminders()
    {
        var (office, home) = ComputersSharing("甲");
        office.Todo("甲").ReminderAt = "2026-12-28T09:00";
        SyncAll(office, home);
        office.Todo("甲").IsCompleted = true;
        office.Sync();
        var download = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var startup = home.RunOnceAsync(async () => { await download.Task; home.Sync(); });
        async Task Tick()
        {
            await home.RunOnceAsync(() => throw new InvalidOperationException("不应重复读取"));
            Assert.Empty(TodoCommandService.CollectDueReminders(home.Settings, new DateTime(2026, 12, 29)));
        }
        var tick = Tick();
        Assert.False(tick.IsCompleted);
        download.SetResult();
        await Task.WhenAll(startup, tick);
        Assert.True(home.Todo("甲").IsCompleted);
    }

    [Fact]
    public void ReminderAfterSync_UsesRemoteCompletionOrOfflineLocalState()
    {
        var (office, home) = ComputersSharing("甲", "乙");
        office.Todo("甲").ReminderAt = office.Todo("乙").ReminderAt = "2026-12-28T09:00";
        SyncAll(office, home);
        office.Todo("甲").IsCompleted = true;
        office.Sync();
        home.Sync();
        Assert.Equal("乙", Assert.Single(TodoCommandService.CollectDueReminders(home.Settings, new DateTime(2026, 12, 29))).Text);
        Directory.Delete(_cloudFolder, true);
        Assert.Throws<DirectoryNotFoundException>(() => office.Sync());
        Assert.Equal("乙", Assert.Single(TodoCommandService.CollectDueReminders(office.Settings, new DateTime(2026, 12, 29))).Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnrestorableBackup_CancelsJoin(bool oversizedConfig)
    {
        using var storage = new StorageService(Path.Combine(_root, "local", "config.json"));
        var fence = new FenceData { Kind = FenceKind.Memo, MemoMode = MemoMode.Checklist };
        var settings = new AppSettings { Fences = [fence] };
        if (oversizedConfig) fence.MemoText = new string('x', BackupArchiveService.MaxConfigJsonBytes);
        else
        {
            string dir = Path.Combine(storage.ConfigDirectory, "memo-assets", fence.Id);
            Directory.CreateDirectory(dir);
            for (int i = 0; i < BackupArchiveService.MaxArchiveEntries; i++)
            {
                string name = $"{i}.png";
                File.WriteAllBytes(Path.Combine(dir, name), [1]);
                fence.MemoAttachments.Add(new MemoAttachment { FileName = name });
            }
        }
        var service = new TodoSyncService(new TodoSyncStore(storage.ConfigDirectory), "office", storage.SaveNow, storage.BackUpBeforeSync);
        Assert.Throws<IOException>(() => service.JoinList(settings, fence, _cloudFolder, ListId, TodoSyncStore.ReadFolder(_cloudFolder), _ => false));
        Assert.Null(settings.TodoSyncFolder);
        Assert.Null(fence.TodoSyncLink);
        Assert.Empty(Directory.GetFiles(Path.Combine(storage.ConfigDirectory, "Backups")));
    }

    [Fact]
    public void FailedRestore_PreservesActiveConfigurationAndAllowsRetry()
    {
        using var storage = new StorageService(Path.Combine(_root, "local", "config.json"));
        var current = new AppSettings { TodoSyncFolder = _cloudFolder, EnableAutoBackup = false };
        var restored = new AppSettings { TodoSyncFolder = "旧目录" };
        storage.SaveNow(current);
        using (File.Open(storage.ConfigPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.True(Record.Exception(() => storage.SaveRestoredSettings(current, restored)) is IOException or UnauthorizedAccessException);
        Assert.Equal(_cloudFolder, current.TodoSyncFolder);
        Assert.Equal(_cloudFolder, storage.Load().TodoSyncFolder);
        storage.SaveRestoredSettings(current, restored);
        Assert.Null(storage.Load().TodoSyncFolder);
    }

    [Fact]
    public void Reminders_AreDeliveredOncePerComputerAndResetOnlyForANewTime()
    {
        var (office, home) = ComputersSharing("甲");
        var now = new DateTime(2026, 12, 28, 12, 0, 0);
        office.Todo("甲").ReminderAt = "2026-12-28T09:00";
        Assert.Single(TodoCommandService.CollectDueReminders(office.Settings, now));
        SyncAll(office, home);
        Assert.Single(TodoCommandService.CollectDueReminders(home.Settings, now));
        home.Todo("甲").IsPinned = true;
        SyncAll(home, office);
        Assert.Empty(TodoCommandService.CollectDueReminders(office.Settings, now));
        Assert.Empty(TodoCommandService.CollectDueReminders(home.Settings, now));
        office.Todo("甲").ReminderAt = "2026-12-28T10:00";
        office.Todo("甲").ReminderNotified = false;
        SyncAll(office, home);
        Assert.Single(TodoCommandService.CollectDueReminders(home.Settings, now));
        office.Todo("甲").ReminderAt = "2026-12-28T11:00";
        office.Todo("甲").IsCompleted = true;
        SyncAll(office, home);
        Assert.Empty(TodoCommandService.CollectDueReminders(home.Settings, now));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void JoinFailsThenRetries_OnlySelectedListIsSharedAndRestoringDisablesSync(bool failBackup)
    {
        using var storage = new StorageService(Path.Combine(_root, "local", "config.json"));
        var fence = new FenceData { Kind = FenceKind.Memo, MemoMode = MemoMode.Checklist,
            MemoChecklist = [new MemoChecklistItem { Text = "工作" }] };
        var personal = new FenceData { Kind = FenceKind.Memo, MemoMode = MemoMode.Checklist,
            MemoChecklist = [new MemoChecklistItem { Text = "私人" }] };
        var settings = new AppSettings { Fences = [fence, personal] };
        bool fail = true;
        var service = new TodoSyncService(new TodoSyncStore(storage.ConfigDirectory), "office",
            s => { if (fail && !failBackup) throw new IOException(); storage.SaveNow(s); },
            s => { if (fail && failBackup) throw new IOException(); storage.BackUpBeforeSync(s); });
        var folder = TodoSyncStore.ReadFolder(_cloudFolder);
        void Join() => service.JoinList(settings, fence, _cloudFolder, ListId, folder, _ => false);
        Assert.Throws<IOException>(Join);
        Assert.Null(settings.TodoSyncFolder);
        Assert.Null(fence.TodoSyncLink);
        Assert.Empty(Directory.GetFiles(_cloudFolder));
        fail = false;
        Join();
        service.UploadIfChanged(_cloudFolder, folder);
        var list = Assert.Single(Assert.Single(TodoSyncStore.ReadFolder(_cloudFolder).Files).Document.Lists);
        Assert.Equal("工作", Assert.Single(TodoSyncMerger.ToChecklist(list)).Text);
        Assert.Null(personal.TodoSyncLink);
        Assert.True(fence.TodoSyncLink!.IsJoined);
        string backup = Directory.GetFiles(Path.Combine(storage.ConfigDirectory, "Backups"), "before-sync-*.ofbackup").First();
        foreach (string source in new[] { backup, storage.ConfigPath })
        {
            var restored = storage.ImportFrom(source)!;
            Assert.Null(restored.TodoSyncFolder);
            Assert.Null(restored.TodoSyncRevision);
            Assert.All(restored.Fences, item => Assert.Null(item.TodoSyncLink));
            Assert.Equal("工作", Assert.Single(restored.Fences[0].MemoChecklist).Text);
        }
    }

    [Fact]
    public void DuplicateIdsInAHandEditedConfig_KeepBothTodos()
    {
        var (office, home) = ComputersSharing("交周报");
        home.Fence.MemoChecklist.Add(new MemoChecklistItem { Id = home.Fence.MemoChecklist[0].Id, Text = "买牛奶" });

        SyncAll(home, office);

        Assert.Equal(["交周报", "买牛奶"], home.Texts);
        Assert.Equal(["交周报", "买牛奶"], office.Texts);
    }
}
