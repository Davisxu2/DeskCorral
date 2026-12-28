using System.IO;
using System.Text;
using DeskCorral.Models;
using DeskCorral.Services;

namespace DeskCorral.Tests;

/// <summary>
/// 新版本写入、旧版本读取：遇到不认识的围栏类型时只降级该围栏，绝不重置整份布局。
/// </summary>
public sealed class ConfigForwardCompatTests : IDisposable
{
    private readonly string _tempDir =
        Path.Combine(Path.GetTempPath(), "DeskCorralForwardCompat_" + Guid.NewGuid().ToString("N"));

    public ConfigForwardCompatTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private const string ConfigWithFutureKind = """
    {
      "schemaVersion": 1,
      "fences": [
        { "id": "a", "title": "常用程序", "kind": "Custom", "left": 10, "top": 10, "width": 300, "height": 200 },
        { "id": "b", "title": "未来的围栏", "kind": "Hologram", "left": 400, "top": 10, "width": 320, "height": 360 },
        { "id": "c", "title": "备忘录", "kind": "Memo", "memoText": "保留我" }
      ]
    }
    """;

    [Fact]
    public void UpgradeFromBeforeTodoSync_PreservesSettingsAndKeepsChecklistLocal()
    {
        string cfg = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(cfg, """
        {
          "schemaVersion": 1,
          "peekHotkey": "Ctrl+Alt+P",
          "fences": [{
            "id": "work", "kind": "Memo", "title": "工作", "left": 240, "memoMode": "Checklist",
            "memoChecklist": [{ "id": "T1", "text": "交周报", "isPinned": true }]
          }]
        }
        """);

        var store = new ConfigFileStore(cfg);
        store.SaveNow(store.Load());
        var settings = store.Load();

        Assert.Equal("Ctrl+Alt+P", settings.PeekHotkey);
        Assert.Null(settings.TodoSyncFolder);
        Assert.Null(settings.TodoSyncRevision);
        var fence = Assert.Single(settings.Fences);
        Assert.Equal(240, fence.Left);
        Assert.Equal(MemoMode.Checklist, fence.MemoMode);
        Assert.Null(fence.TodoSyncLink);
        var todo = Assert.Single(fence.MemoChecklist);
        Assert.Equal("T1", todo.Id);
        Assert.Equal("交周报", todo.Text);
        Assert.True(todo.IsPinned);
    }

    [Fact]
    public void Load_UnknownFenceKind_KeepsLayoutAndRemembersOriginalKind()
    {
        string cfg = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(cfg, ConfigWithFutureKind, Encoding.UTF8);

        var loaded = new ConfigFileStore(cfg).Load();

        Assert.Equal(3, loaded.Fences.Count);
        var future = loaded.Fences.Single(f => f.Id == "b");
        Assert.Equal(FenceKind.Custom, future.Kind);
        Assert.Equal("Hologram", future.UnrecognizedKind);
        Assert.Equal("未来的围栏", future.Title);
        Assert.Equal(400, future.Left);
        Assert.Equal("保留我", loaded.Fences.Single(f => f.Id == "c").MemoText);

        // 原文件留一份备份，但没有被默认布局覆盖
        Assert.Single(Directory.GetFiles(_tempDir, "config.json.bak.*"));
        Assert.Contains("Hologram", File.ReadAllText(cfg));
    }

    [Fact]
    public void SaveThenLoad_UnrecognizedKindSurvivesRoundTrip()
    {
        string cfg = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(cfg, ConfigWithFutureKind, Encoding.UTF8);
        var store = new ConfigFileStore(cfg);

        store.SaveNow(store.Load());
        var reloaded = new ConfigFileStore(cfg).Load();

        var future = reloaded.Fences.Single(f => f.Id == "b");
        Assert.Equal(FenceKind.Custom, future.Kind);
        Assert.Equal("Hologram", future.UnrecognizedKind);
    }

    [Fact]
    public void Load_DowngradedFenceOfKnownKind_IsRestored()
    {
        string cfg = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(cfg, """
        { "fences": [ { "id": "x", "title": "日程", "kind": "Custom", "unrecognizedKind": "Agenda", "agendaDaysAhead": 3 } ] }
        """, Encoding.UTF8);

        var fence = new ConfigFileStore(cfg).Load().Fences.Single();

        Assert.Equal(FenceKind.Agenda, fence.Kind);
        Assert.Null(fence.UnrecognizedKind);
        Assert.Equal(3, fence.AgendaDaysAhead);
        Assert.Empty(Directory.GetFiles(_tempDir, "config.json.bak.*"));
    }

    [Fact]
    public void Load_UnknownNumericKind_IsKeptAsText()
    {
        string cfg = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(cfg, """{ "fences": [ { "id": "n", "kind": 42 } ] }""", Encoding.UTF8);

        var fence = new ConfigFileStore(cfg).Load().Fences.Single();

        Assert.Equal(FenceKind.Custom, fence.Kind);
        Assert.Equal("42", fence.UnrecognizedKind);
    }

    [Fact]
    public void NormalFence_DoesNotWriteUnrecognizedKind()
    {
        var settings = new AppSettings { Fences = [new FenceData { Title = "t" }] };
        string json = Encoding.UTF8.GetString(ConfigFileStore.SerializeToUtf8Bytes(settings));
        Assert.DoesNotContain("unrecognizedKind", json);
    }

    [Fact]
    public void Load_TrulyCorruptFile_StillFallsBackToDefaults()
    {
        string cfg = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(cfg, """{ "fences": [ { "kind": "Hologram", "left": "not a number" } ] }""", Encoding.UTF8);

        var loaded = new ConfigFileStore(cfg).Load();

        Assert.Equal(4, loaded.Fences.Count);
        Assert.Single(Directory.GetFiles(_tempDir, "config.json.bak.*"));
    }

    [Fact]
    public void TryDeserializeUtf8_BackupImportToleratesUnknownKind()
    {
        var settings = ConfigFileStore.TryDeserializeUtf8(Encoding.UTF8.GetBytes(ConfigWithFutureKind));
        Assert.NotNull(settings);
        Assert.Equal("Hologram", settings!.Fences.Single(f => f.Id == "b").UnrecognizedKind);
    }

    /// <summary>旧版本存过的桌宠形象被移除后，只换回默认小猫，其余配置原样保留。</summary>
    [Theory]
    [InlineData("\"RetiredCoat\"")]
    [InlineData("\"4\"")]
    [InlineData("4")]
    public void RemovedPetCoat_FallsBackToDefaultAndKeepsEverythingElse(string coatJson)
    {
        string json = $$"""
        {
          "schemaVersion": 1,
          "peekHotkey": "Ctrl+Alt+P",
          "pet": { "enabled": true, "coat": {{coatJson}}, "scale": 1.3 },
          "fences": [ { "id": "c", "title": "备忘录", "kind": "Memo", "memoText": "保留我" } ]
        }
        """;
        string cfg = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(cfg, json, Encoding.UTF8);
        var store = new ConfigFileStore(cfg);

        AppSettings?[] results =
        [
            store.Load(),
            store.ImportFrom(cfg),
            ConfigFileStore.TryDeserializeUtf8(Encoding.UTF8.GetBytes(json))
        ];

        foreach (var loaded in results)
        {
            Assert.NotNull(loaded);
            Assert.Equal(PetCoat.White, loaded.Pet.Coat);
            Assert.Equal(1.3, loaded.Pet.Scale, precision: 6);
            Assert.Equal("Ctrl+Alt+P", loaded.PeekHotkey);
            Assert.Equal("保留我", Assert.Single(loaded.Fences).MemoText);
        }
    }
}
