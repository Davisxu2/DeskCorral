using DeskCorral.Models;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class TodoSyncMergerTests
{
    private const string ConflictSuffix = TodoSyncMerger.ConflictSuffix;

    /// <summary>一台虚构的电脑：本机清单加上它的同步记录。</summary>
    private sealed class Computer(string name)
    {
        private long _lastNumber;

        public List<MemoChecklistItem> Checklist { get; } = [];
        public TodoSyncList State { get; private set; } = new() { Id = "list", Title = "今日待办" };

        public MemoChecklistItem this[string id] => Checklist.Single(item => item.Id == id);

        public void Add(string id, string text, string? dueDate = null) =>
            Checklist.Add(new MemoChecklistItem { Id = id, Text = text, DueDate = dueDate });

        public void Delete(string id) => Checklist.Remove(this[id]);

        public TodoSyncList Publish()
        {
            Receive();
            return State;
        }

        public void Receive(params TodoSyncList[] others)
        {
            var result = TodoSyncMerger.Synchronize(State, Checklist, others, new TodoSyncStamp(name, _lastNumber + 1));
            if (result.RecordedLocalChanges) _lastNumber++;
            State = result.List;
            Assert.Equal(Describe(TodoSyncMerger.ToChecklist(State)), Describe(Checklist.Where(item => item.Text != "")));
        }

        public void Join(TodoSyncList shared) =>
            State = TodoSyncMerger.Join(shared, Checklist, new TodoSyncStamp(name, ++_lastNumber)).List;
    }

    /// <summary>两台或三台电脑都已收到 T1“给李工发报价单”，截止 12-28。</summary>
    private static (Computer Office, Computer Home, Computer Laptop) ComputersSharingOneTodo()
    {
        var office = new Computer("office");
        var home = new Computer("home");
        var laptop = new Computer("laptop");
        office.Add("T1", "给李工发报价单", "2026-12-28");
        home.Receive(office.Publish());
        laptop.Receive(office.State);
        return (office, home, laptop);
    }

    private static void ExchangeAll(params Computer[] computers)
    {
        var published = computers.Select(computer => computer.Publish()).ToArray();
        foreach (var computer in computers) computer.Receive(published);
    }

    private static string[] Describe(IEnumerable<MemoChecklistItem> checklist) =>
        checklist.OrderBy(item => item.Id, StringComparer.Ordinal)
            .Select(item => $"{item.Id}|{item.Text}|{item.DueDate}|{item.ReminderAt}|{item.IsCompleted}|{item.IsPinned}|{item.Priority}")
            .ToArray();

    private static IEnumerable<T[]> Orders<T>(T[] values) =>
        values.Length <= 1
            ? [values]
            : values.SelectMany((value, index) =>
                Orders(values.Where((_, other) => other != index).ToArray()).Select(rest => (T[])[value, .. rest]));

    /// <summary>按所有先后顺序和分组方式合并，确认结果完全一样后返回该结果。</summary>
    private static List<MemoChecklistItem> MergeInEveryOrder(params TodoSyncList[] versions)
    {
        var expected = TodoSyncMerger.ToChecklist(versions.Aggregate(TodoSyncMerger.Merge));
        foreach (var order in Orders(versions))
        {
            var fromLeft = order.Aggregate(TodoSyncMerger.Merge);
            var fromRight = order.Reverse().Aggregate((merged, next) => TodoSyncMerger.Merge(next, merged));
            Assert.Equal(Describe(expected), Describe(TodoSyncMerger.ToChecklist(fromLeft)));
            Assert.Equal(Describe(expected), Describe(TodoSyncMerger.ToChecklist(fromRight)));

            // 待办在文件里的排列顺序不影响结果
            var reversedItems = fromLeft with { Items = fromLeft.Items.AsEnumerable().Reverse().ToList() };
            Assert.Equal(Describe(expected), Describe(TodoSyncMerger.ToChecklist(reversedItems)));

            // 一边合并一边收到重复的旧文件，结果也不变
            var withRepeats = order.Aggregate(fromLeft, TodoSyncMerger.Merge);
            Assert.Equal(Describe(expected), Describe(TodoSyncMerger.ToChecklist(withRepeats)));
        }
        return expected;
    }

    [Fact]
    public void CompletedOnOneComputer_IsCompletedOnTheOther()
    {
        var (office, home, _) = ComputersSharingOneTodo();
        office["T1"].IsCompleted = true;

        home.Receive(office.Publish());

        Assert.True(Assert.Single(home.Checklist).IsCompleted);
    }

    [Fact]
    public void DifferentAspectsChanged_KeepsBothChangesInOneTodo()
    {
        var (office, home, _) = ComputersSharingOneTodo();
        office["T1"].IsCompleted = true;
        home["T1"].DueDate = "2026-12-30";

        var merged = Assert.Single(MergeInEveryOrder(office.Publish(), home.Publish()));

        Assert.True(merged.IsCompleted);
        Assert.Equal("2026-12-30", merged.DueDate);
    }

    [Fact]
    public void BothChangedContent_KeepsBothTextsAndMarksOneAsConflict()
    {
        var (office, home, laptop) = ComputersSharingOneTodo();
        office["T1"].Text = "给李工发新版报价单";
        home["T1"].Text = "给王工发报价单";

        MergeInEveryOrder(office.Publish(), home.Publish(), laptop.Publish());
        ExchangeAll(office, home);

        Assert.Equal(Describe(office.Checklist), Describe(home.Checklist));
        Assert.Equal(2, office.Checklist.Count);
        Assert.Equal(
            new[] { "给李工发新版报价单", "给王工发报价单" },
            office.Checklist.Select(item => item.Text.Replace(ConflictSuffix, "")).Order(StringComparer.Ordinal));
        var copy = Assert.Single(office.Checklist, item => item.Text.EndsWith(ConflictSuffix));
        Assert.False(copy.IsCompleted);
        Assert.NotEqual("T1", copy.Id);
    }

    [Fact]
    public void BothChangedToTheSameContent_IsNotAConflict()
    {
        var (office, home, _) = ComputersSharingOneTodo();
        office["T1"].Text = home["T1"].Text = "给王工发报价单";

        Assert.Equal("给王工发报价单", Assert.Single(MergeInEveryOrder(office.Publish(), home.Publish())).Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ConflictCopy_CanBeDeletedOrEditedAndStaysResolved(bool deleteCopy)
    {
        var (office, home, laptop) = ComputersSharingOneTodo();
        office["T1"].Text = "给李工发新版报价单";
        home["T1"].Text = "给王工发报价单";
        var beforeResolving = home.Publish();
        ExchangeAll(office, home);

        var copy = office.Checklist.Single(item => item.Text.EndsWith(ConflictSuffix));
        if (deleteCopy) office.Checklist.Remove(copy);
        else copy.Text = "报价单也抄送赵工";
        ExchangeAll(office, home, laptop);
        // 久未更新的旧文件再次出现，也不会让冲突重新产生
        office.Receive(beforeResolving);
        ExchangeAll(office, home, laptop);

        Assert.Equal(deleteCopy ? 1 : 2, office.Checklist.Count);
        Assert.DoesNotContain(office.Checklist, item => item.Text.EndsWith(ConflictSuffix));
        Assert.Equal(Describe(office.Checklist), Describe(home.Checklist));
        Assert.Equal(Describe(office.Checklist), Describe(laptop.Checklist));
    }

    [Fact]
    public void StatusChangesUnseenByDeletion_KeepTheTodoAfterItsConflictWasSplit()
    {
        var (office, home, laptop) = ComputersSharingOneTodo();
        home["T1"].Text = "甲";
        laptop["T1"].Text = "乙";
        office.Receive(home.Publish(), laptop.Publish());
        office["T1"].IsPinned = true;
        office.Checklist.RemoveAll(item => item.Id != "T1");
        office.Publish();
        home.Delete("T1");
        laptop.Receive(home.Publish());
        laptop["T1"].Priority = MemoPriority.High;

        var kept = Assert.Single(MergeInEveryOrder(office.State, home.State, laptop.Publish()));

        Assert.True(kept.IsPinned);
        Assert.Equal(MemoPriority.High, kept.Priority);
    }

    [Fact]
    public void ComputersKeptDifferentVersionsOfAConflict_TodoStillExists()
    {
        var (office, home, laptop) = ComputersSharingOneTodo();
        office["T1"].IsPinned = true;
        ExchangeAll(office, home, laptop);
        home["T1"].Text = "甲";
        laptop["T1"].Text = "乙";
        office.Receive(home.Publish());
        office["T1"].Text = "丙";
        var sawHomeAndLaptop = new Computer("s1");
        sawHomeAndLaptop.Receive(home.State, laptop.Publish());
        var sawLaptopAndOffice = new Computer("s3");
        sawLaptopAndOffice.Receive(laptop.State, office.Publish());
        foreach (var computer in new[] { sawHomeAndLaptop, sawLaptopAndOffice })
            computer.Checklist.RemoveAll(item => item.Id != "T1");

        var merged = MergeInEveryOrder(
            office.State, home.State, laptop.State, sawHomeAndLaptop.Publish(), sawLaptopAndOffice.Publish());

        Assert.True(Assert.Single(merged).IsPinned);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OutdatedDeletion_DoesNotRemoveATodoWhoseVersionsWereAllSplit(bool deletedEarlier)
    {
        var (office, home, laptop) = ComputersSharingOneTodo();
        if (deletedEarlier)
        {
            home.Delete("T1");
            laptop["T1"].Text = "删除时没看过的修改";
            ExchangeAll(office, home, laptop);
        }
        home["T1"].Text = "甲";
        laptop["T1"].Text = "乙";
        office.Receive(home.Publish());
        office["T1"].Text = "丙";
        home.Receive(laptop.Publish());
        home.Checklist.RemoveAll(item => item.Id != "T1");
        laptop.Receive(office.Publish());
        laptop.Checklist.RemoveAll(item => item.Id != "T1");

        Assert.Equal("T1", Assert.Single(MergeInEveryOrder(office.State, home.Publish(), laptop.Publish())).Id);
    }

    [Fact]
    public void OutdatedConflictCopy_IsRemovedInsteadOfSpreadingAsANewTodo()
    {
        var (office, home, laptop) = ComputersSharingOneTodo();
        laptop["T1"].Text = "甲";
        office["T1"].Text = "乙";
        laptop.Receive(office.Publish());
        home["T1"].Text = "乙";
        laptop.Receive(home.Publish());

        ExchangeAll(office, home, laptop);

        Assert.Equal(2, office.Checklist.Count);
        Assert.Equal(Describe(office.Checklist), Describe(laptop.Checklist));
    }

    [Fact]
    public void ConflictCopyConflictsAgain_KeepsBothTextsWithoutRepeatingTheSuffix()
    {
        var (_, home, laptop) = ComputersSharingOneTodo();
        home["T1"].Text = "甲";
        laptop["T1"].Text = "乙";
        ExchangeAll(home, laptop);
        // 两台都把副本改了，并保留末尾的标记
        home.Checklist.Single(item => item.Id != "T1").Text = "丙" + ConflictSuffix;
        laptop.Checklist.Single(item => item.Id != "T1").Text = "丁" + ConflictSuffix;

        var merged = MergeInEveryOrder(home.Publish(), laptop.Publish());

        Assert.Equal(3, merged.Count);
        Assert.Contains(merged, item => item.Text == "丙" + ConflictSuffix);
        Assert.Contains(merged, item => item.Text == "丁" + ConflictSuffix);
    }

    /// <summary>副本改过或删过之后，T1 又出现和副本相同的内容，并再次冲突。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SameTextConflictsAgainAfterItsCopyWasHandled_IsNotLost(bool deleteCopy)
    {
        var (_, home, laptop) = ComputersSharingOneTodo();
        home["T1"].Text = "甲";
        laptop["T1"].Text = "乙";
        ExchangeAll(home, laptop);
        var copy = laptop.Checklist.Single(item => item.Id != "T1");
        string conflictedText = copy.Text.Replace(ConflictSuffix, "");

        laptop["T1"].Text = conflictedText;
        laptop.Publish();
        copy.Text = "丙";
        if (deleteCopy)
        {
            laptop.Publish();
            laptop.Checklist.Remove(copy);
        }
        home["T1"].Text = "丁";

        var texts = MergeInEveryOrder(home.Publish(), laptop.Publish())
            .Select(item => item.Text.Replace(ConflictSuffix, "")).ToList();
        Assert.Contains(conflictedText, texts);
        Assert.Contains("丁", texts);
        Assert.Equal(!deleteCopy, texts.Contains("丙"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DeletedText_DoesNotReturnWithAnUnseenNewText(bool deletedByAnotherComputer)
    {
        var (office, home, laptop) = ComputersSharingOneTodo();
        home["T1"].Text = "已删的文字";
        var deleting = deletedByAnotherComputer ? office : home;
        deleting.Receive(home.Publish());
        deleting.Delete("T1");
        laptop["T1"].Text = "新的文字";

        var merged = MergeInEveryOrder(office.Publish(), home.Publish(), laptop.Publish());

        Assert.Equal("新的文字", Assert.Single(merged).Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DeletedWithoutSeeingTheOtherChange_KeepsTheTodo(bool changeDueDate)
    {
        var (office, home, laptop) = ComputersSharingOneTodo();
        office.Delete("T1");
        if (changeDueDate) home["T1"].DueDate = "2026-12-30";
        else home["T1"].IsCompleted = true;

        MergeInEveryOrder(office.Publish(), home.Publish(), laptop.Publish());
        ExchangeAll(office, home);

        Assert.Equal(Describe(office.Checklist), Describe(home.Checklist));
        var kept = Assert.Single(office.Checklist);
        Assert.Equal(changeDueDate ? "2026-12-30" : "2026-12-28", kept.DueDate);
        Assert.Equal(!changeDueDate, kept.IsCompleted);
    }

    [Fact]
    public void DeletedAfterSeeingTheOtherChange_StaysDeleted()
    {
        var (office, home, laptop) = ComputersSharingOneTodo();
        home["T1"].DueDate = "2026-12-30";
        office.Receive(home.Publish());
        office.Delete("T1");

        Assert.Empty(MergeInEveryOrder(office.Publish(), home.Publish(), laptop.Publish()));
    }

    [Fact]
    public void OfflineForDays_AddsItsTodosWithoutRevivingDeletedOne()
    {
        var office = new Computer("office");
        var home = new Computer("home");
        var laptop = new Computer("laptop");
        office.Add("T4", "订会议室");
        home.Receive(office.Publish());
        laptop.Receive(office.State);

        laptop.Add("T2", "买牛奶");
        laptop.Add("T3", "写周报");
        office.Delete("T4");
        home.Receive(office.Publish());
        MergeInEveryOrder(office.Publish(), home.Publish(), laptop.Publish());
        ExchangeAll(office, home, laptop);

        foreach (var computer in new[] { office, home, laptop })
            Assert.Equal(["T2", "T3"], computer.Checklist.Select(item => item.Id).Order());
    }

    [Fact]
    public void StaleConflictCopyOfAFile_DoesNotOverwriteNewerContentButKeepsItsOwnTodo()
    {
        var (office, home, _) = ComputersSharingOneTodo();
        office.Add("T2", "只在副本里的待办");
        var staleCopy = office.Publish();
        home["T1"].Text = "给李工发新版报价单";
        var newer = home.Publish();

        var merged = MergeInEveryOrder(newer, staleCopy);

        Assert.Equal(["T1", "T2"], merged.Select(item => item.Id).Order());
        Assert.Equal("给李工发新版报价单", merged.Single(item => item.Id == "T1").Text);
    }

    [Fact]
    public void ChangeMadeAfterSeeingTheOther_WinsWithoutConflict()
    {
        // 同步记录里没有时间，家里的时钟快几天也不影响结果
        var (office, home, _) = ComputersSharingOneTodo();
        home["T1"].Text = "给王工发报价单";
        office.Receive(home.Publish());
        office["T1"].Text = "给赵工发报价单";

        Assert.Equal("给赵工发报价单", Assert.Single(MergeInEveryOrder(home.State, office.Publish())).Text);
    }

    [Fact]
    public void RestoredByAnOfflineChange_AlwaysReturnsWithTheLatestText()
    {
        var (office, home, laptop) = ComputersSharingOneTodo();
        office["T1"].Text = "给李工发新版报价单";
        office["T1"].Priority = MemoPriority.High;
        home.Receive(office.Publish());
        home.Delete("T1");
        laptop["T1"].IsCompleted = true;
        TodoSyncList[] versions = [office.Publish(), home.Publish(), laptop.Publish()];

        var restored = Assert.Single(MergeInEveryOrder(versions));
        Assert.Equal("给李工发新版报价单", restored.Text);
        Assert.Equal("2026-12-28", restored.DueDate);
        Assert.Equal(MemoPriority.High, restored.Priority);
        Assert.True(restored.IsCompleted);

        // 三台电脑各自按任意顺序逐个收到文件，最后看到的也一样
        foreach (var order in Orders(versions))
        {
            var receiver = new Computer("receiver");
            foreach (var version in order) receiver.Receive(version);
            Assert.Equal(Describe([restored]), Describe(receiver.Checklist));
        }
    }

    [Fact]
    public void DeletedTodo_KeepsItsFieldsInTheSyncRecord()
    {
        var (office, _, _) = ComputersSharingOneTodo();
        office.Delete("T1");

        var deleted = Assert.Single(office.Publish().Items);
        Assert.Equal("给李工发报价单", Assert.Single(deleted.Content.Writes).Value.Text);
        Assert.Empty(TodoSyncMerger.ToChecklist(office.State));
    }

    [Fact]
    public void ThreeComputersChangedContent_KeepsAllThreeTextsInEveryOrder()
    {
        var (office, home, laptop) = ComputersSharingOneTodo();
        office["T1"].Text = "甲";
        home["T1"].Text = "乙";
        laptop["T1"].Text = "丙";

        var merged = MergeInEveryOrder(office.Publish(), home.Publish(), laptop.Publish());

        Assert.Equal(
            new[] { "丙", "乙", "甲" }.Order(StringComparer.Ordinal),
            merged.Select(item => item.Text.Replace(ConflictSuffix, "")).Order(StringComparer.Ordinal));
        Assert.Equal(2, merged.Count(item => item.Text.EndsWith(ConflictSuffix)));
    }

    [Fact]
    public void ConflictingStatus_KeepsTheSideLessLikelyToBeMissed()
    {
        var (office, home, _) = ComputersSharingOneTodo();
        office["T1"].IsCompleted = office["T1"].IsPinned = true;
        office["T1"].Priority = MemoPriority.Medium;
        home.Receive(office.Publish());

        // 两边互不知情：办公室来回改了一次，家里只改一次
        office["T1"].IsCompleted = office["T1"].IsPinned = false;
        office.Publish();
        office["T1"].IsCompleted = office["T1"].IsPinned = true;
        office["T1"].Priority = MemoPriority.None;
        home["T1"].IsCompleted = home["T1"].IsPinned = false;
        home["T1"].Priority = MemoPriority.High;

        var merged = Assert.Single(MergeInEveryOrder(office.Publish(), home.Publish()));
        Assert.False(merged.IsCompleted);
        Assert.True(merged.IsPinned);
        Assert.Equal(MemoPriority.High, merged.Priority);
    }

    [Fact]
    public void MergingTheSameFilesTenTimes_ChangesNothing()
    {
        var (office, home, _) = ComputersSharingOneTodo();
        office["T1"].Text = "甲";
        home["T1"].Text = "乙";
        ExchangeAll(office, home);
        var once = Describe(office.Checklist);
        var state = office.State;

        for (int i = 0; i < 10; i++) office.Receive(home.State, state);

        Assert.Equal(once, Describe(office.Checklist));
        var repeated = TodoSyncMerger.Synchronize(office.State, office.Checklist, [state], new TodoSyncStamp("office", 99));
        Assert.False(repeated.RecordedLocalChanges);
        Assert.False(repeated.ChecklistChanged);
    }

    [Fact]
    public void RejoiningOnOriginalComputer_PreservesBothVersions()
    {
        var office = new Computer("office");
        office.Add("T1", "甲");
        var original = office.Publish();
        office["T1"].Text = "乙";
        office.Join(original);
        office.Receive(original);
        Assert.Equal(["甲", "乙" + ConflictSuffix], office.Checklist.Select(item => item.Text));
    }

    [Fact]
    public void Join_KeepsContentRestoredByConcurrentPin()
    {
        var (office, home, _) = ComputersSharingOneTodo();
        office.Delete("T1");
        home["T1"].IsPinned = true;
        foreach (var order in Orders([office.Publish(), home.Publish()]))
        {
            var laptop = new Computer("laptop");
            laptop.Add("T1", "乙");
            laptop.Join(order.Aggregate(TodoSyncMerger.Merge));
            laptop.Receive(order);
            laptop.Receive(order);
            Assert.Equal(2, laptop.Checklist.Count);
            Assert.Contains(laptop.Checklist, item => item.Text.StartsWith("给李工发报价单"));
            Assert.Contains(laptop.Checklist, item => item.Text.StartsWith("乙"));
        }
    }

    [Fact]
    public void ReusedStamp_DeletionOnlyCoversTheVersionSeen()
    {
        var office = new Computer("office");
        var restored = new Computer("office");
        office.Add("T1", "甲");
        office.Publish();
        office.Delete("T1");
        restored.Add("T1", "乙");
        foreach (var order in Orders([office.Publish(), restored.Publish()]))
        {
            var home = new Computer("home");
            home.Receive(order);
            home.Receive(order);
            Assert.Equal("乙", Assert.Single(home.Checklist).Text);
        }
    }

    [Fact]
    public void ReusedStamp_PreservesBothVersionsInEitherOrder()
    {
        var first = new Computer("office");
        var restored = new Computer("office");
        first.Add("T1", "甲");
        restored.Add("T1", "乙");
        foreach (var order in Orders([first.Publish(), restored.Publish()]))
        {
            var home = new Computer("home");
            home.Receive(order);
            home.Receive(order);
            Assert.Equal(["乙", "甲" + ConflictSuffix], home.Checklist.Select(item => item.Text));
        }
    }

    [Fact]
    public void Join_KeepsEverythingAndMatchesIdenticalTodos()
    {
        var office = new Computer("office");
        office.Add("O1", "交周报");
        office.Add("O2", "订会议室");
        var home = new Computer("home");
        home.Add("H1", "交周报");
        home.Add("H2", "买牛奶");
        home["H1"].ReminderNotified = true;

        home.Join(office.Publish());
        office.Receive(home.State);

        Assert.Equal(["交周报", "买牛奶", "订会议室"], home.Checklist.Select(item => item.Text));
        Assert.Equal("O1", home.Checklist[0].Id);
        Assert.True(home.Checklist[0].ReminderNotified);
        Assert.Equal(Describe(home.Checklist), Describe(office.Checklist));
    }

    [Fact]
    public void Join_KeepsBothWhenOnlyOneIsCompleted()
    {
        var office = new Computer("office");
        office.Add("O1", "交周报");
        office.Add("O2", "订会议室");
        var home = new Computer("home");
        home.Add("H1", "交周报");
        home.Add("H2", "买牛奶");
        home["H1"].IsCompleted = true;

        home.Join(office.Publish());

        Assert.Equal(4, home.Checklist.Count);
        Assert.Equal(2, home.Checklist.Count(item => item.Text == "交周报"));
    }

    [Fact]
    public void Join_SameIdWithDifferentContent_KeepsBothAndPrefersUnfinished()
    {
        var office = new Computer("office");
        office.Add("T1", "交周报");
        office["T1"].IsCompleted = true;
        var home = new Computer("home");
        home.Add("T1", "交月报");
        home["T1"].Priority = MemoPriority.High;

        home.Join(office.Publish());

        Assert.Equal(2, home.Checklist.Count);
        Assert.False(home["T1"].IsCompleted);
        Assert.Equal(MemoPriority.High, home["T1"].Priority);
    }

    [Fact]
    public void Join_KeepsLocalTodoThatWasDeletedElsewhere()
    {
        var (office, _, _) = ComputersSharingOneTodo();
        office.Delete("T1");
        var rejoining = new Computer("rejoining");
        rejoining.Add("T1", "给李工发报价单", "2026-12-28");

        rejoining.Join(office.Publish());
        office.Receive(rejoining.State);

        Assert.Equal("给李工发报价单", Assert.Single(office.Checklist).Text);
    }

    [Fact]
    public void Synchronize_KeepsLocalOrderBlankRowAndReminderState()
    {
        var office = new Computer("office");
        office.Add("A", "甲");
        office.Add("B", "乙");
        office["A"].ReminderAt = office["B"].ReminderAt = "2026-12-28T09:00";
        var home = new Computer("home");
        home.Receive(office.Publish());
        home.Checklist.Reverse();
        home.Checklist.Add(new MemoChecklistItem { Id = "blank" });
        foreach (var item in home.Checklist) item.ReminderNotified = true;

        office["A"].ReminderAt = "2026-12-29T09:00";
        office["B"].Text = "乙改";
        office.Add("C", "丙");
        home.Receive(office.Publish());

        Assert.Equal(["B", "A", "blank", "C"], home.Checklist.Select(item => item.Id));
        Assert.False(home["A"].ReminderNotified);
        Assert.True(home["B"].ReminderNotified);
        Assert.DoesNotContain(home.State.Items, item => item.Id == "blank");
    }

    /// <summary>反复使用少量相同文字，专门触发“同样内容再次冲突”和“副本与原待办文字相同”。</summary>
    [Fact]
    public void RandomHistoriesReusingTheSameTexts_NeverLoseALatestText()
    {
        string[] texts = ["甲", "乙", "丙"];
        for (int seed = 0; seed < 2000; seed++)
        {
            var random = new Random(seed);
            var (office, home, laptop) = ComputersSharingOneTodo();
            Computer[] computers = [office, home, laptop];
            for (int step = 0; step < 20; step++)
            {
                var computer = computers[random.Next(3)];
                if (computer.Checklist.Count > 0)
                {
                    var todo = computer.Checklist[random.Next(computer.Checklist.Count)];
                    switch (random.Next(7))
                    {
                        case 0: todo.Text = texts[random.Next(3)]; break;
                        case 1: todo.Text = computer.Checklist[random.Next(computer.Checklist.Count)].Text; break;
                        case 2: todo.IsCompleted = !todo.IsCompleted; break;
                        case 3: computer.Checklist.Remove(todo); break;
                        case 4: todo.IsPinned = !todo.IsPinned; break;
                        case 5: todo.Priority = (MemoPriority)random.Next(3); break;
                        default: computer.Checklist.Reverse(); break;
                    }
                }
                computer.Publish();
                if (random.Next(2) == 0) computer.Receive(computers[random.Next(3)].State);
            }

            // 每台最后把第一条改成固定文字，其他电脑都没看过
            var latestTexts = new List<string>();
            var latestStatusIds = new List<string>();
            foreach (var computer in computers.Where(computer => computer.Checklist.Count > 0))
            {
                var todo = computer.Checklist[0];
                todo.Text = "占位";
                computer.Publish();
                todo.Text = texts[random.Next(3)];
                latestTexts.Add(todo.Text);
                var onlyStatusChanged = computer.Checklist[^1];
                onlyStatusChanged.IsPinned = !onlyStatusChanged.IsPinned;
                latestStatusIds.Add(onlyStatusChanged.Id);
                computer.Publish();
            }

            var merged = MergeInEveryOrder(computers.Select(computer => computer.State).ToArray());
            var mergedTexts = merged.Select(item => item.Text.Replace(ConflictSuffix, "")).ToList();
            Assert.All(latestTexts, text => Assert.Contains(text, mergedTexts));
            Assert.All(latestStatusIds, id => Assert.Contains(merged, item => item.Id == id));

            for (int round = 0; round < 2; round++) ExchangeAll(computers);
            Assert.All(computers, computer => Assert.Equal(Describe(merged), Describe(computer.Checklist)));
        }
    }

    [Fact]
    public void RandomHistories_ConvergeInEveryOrderWithoutLosingUnseenText()
    {
        for (int seed = 0; seed < 300; seed++)
        {
            var random = new Random(seed);
            Computer[] computers = [new("office"), new("home"), new("laptop")];
            int nextValue = 0;
            for (int step = 0; step < 25; step++)
            {
                var computer = computers[random.Next(3)];
                var todo = computer.Checklist.Count == 0 ? null : computer.Checklist[random.Next(computer.Checklist.Count)];
                switch (random.Next(8))
                {
                    case 0: computer.Add($"T{nextValue}", $"新增{nextValue++}"); break;
                    case 1 when todo != null: todo.Text = $"修改{nextValue++}"; break;
                    case 2 when todo != null: computer.Checklist.Remove(todo); break;
                    case 3 when todo != null: todo.IsCompleted = !todo.IsCompleted; break;
                    case 4 when todo != null: todo.IsPinned = !todo.IsPinned; break;
                    case 5 when todo != null: todo.Priority = (MemoPriority)random.Next(3); break;
                    default: computer.Receive(computers[random.Next(3)].State); break;
                }
                computer.Publish();
            }

            // 每台电脑最后各新增一条、改一条，其他电脑都没看过，合并后必须都在
            var unseenTexts = new List<string>();
            foreach (var computer in computers)
            {
                if (computer.Checklist.Count > 0)
                {
                    computer.Checklist[0].Text = $"最后修改{nextValue++}";
                    unseenTexts.Add(computer.Checklist[0].Text);
                }
                computer.Add($"T{nextValue}", $"最后新增{nextValue++}");
                unseenTexts.Add(computer.Checklist[^1].Text);
                computer.Publish();
            }

            var merged = MergeInEveryOrder(computers.Select(computer => computer.State).ToArray());
            var texts = merged.Select(item => item.Text.Replace(ConflictSuffix, "")).ToList();
            Assert.All(unseenTexts, text => Assert.Single(texts, text));

            ExchangeAll(computers);
            Assert.All(computers, computer => Assert.Equal(Describe(merged), Describe(computer.Checklist)));
        }
    }
}
