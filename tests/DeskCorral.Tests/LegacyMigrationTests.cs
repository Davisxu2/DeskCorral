using System.IO;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class LegacyMigrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"DeskCorralMigration_{Guid.NewGuid():N}");
    private string Legacy => Path.Combine(_root, "OpenFences");
    private string Target => Path.Combine(_root, "DeskCorral");

    public LegacyMigrationTests() => Directory.CreateDirectory(Legacy);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* ignore */ }
    }

    [Fact]
    public void CopiesEverythingAndKeepsLegacyFiles()
    {
        File.WriteAllText(Path.Combine(Legacy, "config.json"), "{\"a\":1}");
        File.WriteAllBytes(Path.Combine(Legacy, "google-calendar.dat"), [1, 2, 3]);
        string asset = Path.Combine("memo-assets", "memo01", "shot.png");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Legacy, asset))!);
        File.WriteAllBytes(Path.Combine(Legacy, asset), [4, 5]);

        Assert.True(LegacyMigration.MigrateConfigDirectory(Legacy, Target));

        Assert.Equal("{\"a\":1}", File.ReadAllText(Path.Combine(Target, "config.json")));
        Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(Target, "google-calendar.dat")));
        Assert.Equal([4, 5], File.ReadAllBytes(Path.Combine(Target, asset)));
        Assert.False(File.Exists(Path.Combine(Target, "config.json.migrating")));
        Assert.True(File.Exists(Path.Combine(Legacy, "config.json")));
        Assert.True(File.Exists(Path.Combine(Legacy, asset)));
    }

    [Fact]
    public void NeverOverwritesExistingNewConfig()
    {
        File.WriteAllText(Path.Combine(Legacy, "config.json"), "old");
        Directory.CreateDirectory(Target);
        File.WriteAllText(Path.Combine(Target, "config.json"), "new");

        Assert.False(LegacyMigration.MigrateConfigDirectory(Legacy, Target));
        Assert.Equal("new", File.ReadAllText(Path.Combine(Target, "config.json")));
    }

    [Fact]
    public void DoesNothingWithoutLegacyConfig()
    {
        Assert.False(LegacyMigration.MigrateConfigDirectory(Legacy, Target));
        Assert.False(LegacyMigration.MigrateConfigDirectory(Path.Combine(_root, "missing"), Target));
        Assert.False(Directory.Exists(Target));
    }

    [Fact]
    public void FailedCopyLeavesNoConfigSoNextStartRetries()
    {
        File.WriteAllText(Path.Combine(Legacy, "config.json"), "old");
        string dat = Path.Combine(Legacy, "google-calendar.dat");
        File.WriteAllBytes(dat, [1]);

        using (new FileStream(dat, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => LegacyMigration.MigrateConfigDirectory(Legacy, Target));
            Assert.False(File.Exists(Path.Combine(Target, "config.json")));
        }

        Assert.True(LegacyMigration.MigrateConfigDirectory(Legacy, Target));
        Assert.Equal("old", File.ReadAllText(Path.Combine(Target, "config.json")));
    }

    [Fact]
    public void PortableModeKeepsUsingLegacyDataFolder()
    {
        string legacyData = Path.Combine(_root, "OpenFences_Data");
        Directory.CreateDirectory(legacyData);
        Assert.True(AppPathResolver.IsPortableMode(_root));
        Assert.Equal(legacyData, AppPathResolver.GetDefaultConfigDirectory(_root));
        Assert.Equal(Path.Combine(legacyData, "Backups"), AppPathResolver.GetAutoBackupDirectory(legacyData, _root));

        string newData = Path.Combine(_root, AppPathResolver.PortableDataFolderName);
        Directory.CreateDirectory(newData);
        Assert.Equal(newData, AppPathResolver.GetDefaultConfigDirectory(_root));
    }
}
