using System.IO;
using System.Text;
using DeskCorral.Models;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class OnboardingTests : IDisposable
{
    private readonly string _tempDir;

    public OnboardingTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DeskCorralOnboardingTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void CreateDefaultSettings_IncludesTodayTodoMemoAndOnboardingPending()
    {
        var defaults = StorageService.CreateDefaultSettings();
        Assert.False(defaults.OnboardingCompleted);
        var memo = Assert.Single(defaults.Fences, f => f.Kind == FenceKind.Memo);
        Assert.Equal("今日待办", memo.Title);
        Assert.Equal(MemoMode.Checklist, memo.MemoMode);
        Assert.NotEmpty(memo.MemoChecklist);
    }

    [Fact]
    public void LegacyConfigWithoutOnboardingField_MigratesAsCompletedWithoutPopup()
    {
        string cfgPath = Path.Combine(_tempDir, "legacy.json");
        File.WriteAllText(cfgPath, """{"schemaVersion":1,"fences":[{"id":"f1","title":"旧围栏","kind":"Custom"}]}""", Encoding.UTF8);

        using var storage = new StorageService(cfgPath);
        var loaded = storage.Load();
        Assert.True(loaded.OnboardingCompleted);
    }

    [Fact]
    public void PreviewAndApplyOnboardingCategories_MatchCountsAndLeaveOriginalsIntact()
    {
        string fakeDesktop = Path.Combine(_tempDir, "Desktop");
        Directory.CreateDirectory(fakeDesktop);

        string pdfFile = Path.Combine(fakeDesktop, "报价单.pdf");
        string xlsxFile = Path.Combine(fakeDesktop, "月度报表.xlsx");
        string pngFile = Path.Combine(fakeDesktop, "截图.png");
        File.WriteAllText(pdfFile, "pdf-content");
        File.WriteAllText(xlsxFile, "xlsx-content");
        File.WriteAllText(pngFile, "png-content");

        var settings = StorageService.CreateDefaultSettings();
        var selected = AutoRuleEngine.OnboardingCategories
            .Where(c => c.Key is "docs" or "sheets" or "images")
            .ToList();

        var preview = AutoRuleEngine.PreviewOnboardingMatches([fakeDesktop], settings, selected);
        Assert.Equal(1, preview["docs"]);
        Assert.Equal(1, preview["sheets"]);
        Assert.Equal(1, preview["images"]);
        Assert.Equal(4, settings.Fences.Count); // 干跑不能改 settings

        var result = AutoRuleEngine.ApplyOnboardingCategories(settings, [fakeDesktop], selected, ensureTodayMemo: false);
        Assert.Equal(3, result.AddedCount);
        // 取消保留「今日待办」时默认新手待办应被清理；表格/图片应精确进入对应新围栏，不被旧预置规则截胡
        Assert.DoesNotContain(settings.Fences, f => f.Kind == FenceKind.Memo);
        Assert.Single(settings.Fences.First(f => f.Title == "表格与汇报").Items);
        Assert.Single(settings.Fences.First(f => f.Title == "图片与素材").Items);
        Assert.True(File.Exists(pdfFile));
        Assert.True(File.Exists(xlsxFile));
        Assert.True(File.Exists(pngFile));
    }

    [Fact]
    public void PreviewFolders_CountsOnlyDirectoriesWithoutCreatingFences()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "项目"));
        File.WriteAllText(Path.Combine(_tempDir, "说明.txt"), "text");
        var settings = new AppSettings();
        var folders = AutoRuleEngine.OnboardingCategories.Single(c => c.Key == "folders");
        var counts = AutoRuleEngine.PreviewOnboardingMatches([_tempDir], settings, [folders]);
        Assert.Equal(1, counts["folders"]);
        Assert.Empty(settings.Fences);
    }

    [Fact]
    public void ApplyOnboardingCategories_KeepsUserEditedRuleWithDefaultName()
    {
        var settings = StorageService.CreateDefaultSettings();
        var designFence = new FenceData { Title = "设计稿", Kind = FenceKind.Custom };
        settings.Fences.Add(designFence);

        var edited = settings.Rules.Single(r => r.Name == "图片与音视频");
        edited.Extensions = ".psd,.png,.fig";
        edited.TargetFenceId = designFence.Id;

        var selected = AutoRuleEngine.OnboardingCategories.Where(c => c.Key == "docs").ToList();
        AutoRuleEngine.ApplyOnboardingCategories(settings, [], selected, ensureTodayMemo: true);

        var kept = Assert.Single(settings.Rules, r => r.Name == "图片与音视频");
        Assert.Equal(".psd,.png,.fig", kept.Extensions);
        Assert.Equal(designFence.Id, kept.TargetFenceId);
        // 仍保持出厂状态的预置规则照常被向导替换
        Assert.DoesNotContain(settings.Rules, r => r.Name == "压缩归档文件");
    }

    [Theory]
    [InlineData("应用与快捷方式", ".lnk,.url,.exe,.bat,.cmd,.msi", "", true)]
    [InlineData("应用与快捷方式", "msi, .EXE ,.cmd,.bat,.url,.lnk", "", true)]
    [InlineData("应用与快捷方式", ".lnk,.url,.exe", "", false)]
    [InlineData("应用与快捷方式", ".lnk,.url,.exe,.bat,.cmd,.msi", "setup", false)]
    [InlineData("我的规则", ".zip,.7z,.rar,.tar,.gz", "", false)]
    public void IsUnmodifiedDefaultPresetRule_RequiresFactoryExtensions(string name, string extensions, string nameContains, bool expected)
    {
        var rule = new AutoRule { Name = name, Extensions = extensions, NameContains = nameContains };
        Assert.Equal(expected, AutoRuleEngine.IsUnmodifiedDefaultPresetRule(rule));
    }

    [Fact]
    public void ConfigLoad_CorruptFile_BacksUpThenUsesDefaults()
    {
        string cfgPath = Path.Combine(_tempDir, "corrupt.json");
        File.WriteAllText(cfgPath, "{ not json", Encoding.UTF8);

        var loaded = new ConfigFileStore(cfgPath).Load();

        Assert.Equal(4, loaded.Fences.Count);
        Assert.Single(Directory.GetFiles(_tempDir, "corrupt.json.bak.*"));
    }

    [Fact]
    public void ConfigLoad_LockedFile_ThrowsAndNeverOverwrites()
    {
        string cfgPath = Path.Combine(_tempDir, "locked.json");
        const string original = """{"schemaVersion":1,"fences":[{"id":"f1","title":"我的围栏","kind":"Custom"}]}""";
        File.WriteAllText(cfgPath, original, Encoding.UTF8);

        using (new FileStream(cfgPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Throws<ConfigUnreadableException>(() => new ConfigFileStore(cfgPath).Load());
        }

        Assert.Equal(original, File.ReadAllText(cfgPath, Encoding.UTF8));
        Assert.Empty(Directory.GetFiles(_tempDir, "locked.json.bak.*"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
