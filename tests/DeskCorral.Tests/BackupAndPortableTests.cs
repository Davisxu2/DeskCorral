using System.IO;
using System.IO.Compression;
using DeskCorral.Models;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class BackupAndPortableTests
{
    [Fact]
    public void AppPathResolver_DetectsPortableFlagAndDataDirectoryWithoutPollution()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"OF_PortableTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            Assert.False(AppPathResolver.IsPortableMode(tempRoot));
            Assert.Equal(AppPathResolver.GetStandardConfigDirectory(), AppPathResolver.GetDefaultConfigDirectory(tempRoot));

            File.WriteAllText(Path.Combine(tempRoot, "portable.flag"), string.Empty);
            Assert.True(AppPathResolver.IsPortableMode(tempRoot));

            string expectedData = Path.Combine(tempRoot, AppPathResolver.PortableDataFolderName);
            Assert.Equal(expectedData, AppPathResolver.GetDefaultConfigDirectory(tempRoot));
            Assert.Equal(Path.Combine(expectedData, "Backups"), AppPathResolver.GetAutoBackupDirectory(expectedData, tempRoot));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void BackupArchiveService_ExportsAndRestoresConfigPlusMemoAssetsAndRejectsZipSlip()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"OF_ArchiveTest_{Guid.NewGuid():N}");
        string srcConfigDir = Path.Combine(tempRoot, "src");
        string dstConfigDir = Path.Combine(tempRoot, "dst");
        Directory.CreateDirectory(srcConfigDir);
        Directory.CreateDirectory(dstConfigDir);

        try
        {
            const string fenceId = "memo01";
            const string imgName = "shot_01.png";
            byte[] fakePng = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4];

            string srcAssets = Path.Combine(srcConfigDir, "memo-assets", fenceId);
            Directory.CreateDirectory(srcAssets);
            File.WriteAllBytes(Path.Combine(srcAssets, imgName), fakePng);

            var settings = new AppSettings
            {
                EnableEdgeDocking = false,
                Fences =
                [
                    new FenceData
                    {
                        Id = fenceId,
                        Title = "项目待办",
                        Kind = FenceKind.Memo,
                        DockEdge = FenceDockEdge.Right,
                        MemoMode = MemoMode.Checklist,
                        MemoAttachments = [new MemoAttachment { FileName = imgName, Caption = "截图" }]
                    }
                ]
            };

            string archivePath = Path.Combine(tempRoot, "full-backup.ofbackup");
            BackupArchiveService.ExportArchive(archivePath, settings, srcConfigDir);
            Assert.True(File.Exists(archivePath));

            // 注入一条恶意路径穿越条目 ../../evil.dll，验证导出包与导入端防护
            using (var zip = ZipFile.Open(archivePath, ZipArchiveMode.Update))
            {
                var evil = zip.CreateEntry("memo-assets/../../evil.dll");
                using var s = evil.Open();
                s.Write([1, 2, 3]);
            }

            var restored = BackupArchiveService.ImportArchiveOrJson(archivePath, dstConfigDir);
            Assert.NotNull(restored);
            Assert.False(restored!.EnableEdgeDocking);
            Assert.Single(restored.Fences);
            Assert.Equal(FenceDockEdge.Right, restored.Fences[0].DockEdge);

            string restoredAsset = Path.Combine(dstConfigDir, "memo-assets", fenceId, imgName);
            Assert.True(File.Exists(restoredAsset));
            Assert.Equal(fakePng, File.ReadAllBytes(restoredAsset));
            Assert.False(File.Exists(Path.Combine(dstConfigDir, "evil.dll")));
            Assert.False(File.Exists(Path.Combine(tempRoot, "evil.dll")));

            // 兼容旧版 .json 导入
            string jsonPath = Path.Combine(tempRoot, "legacy.json");
            BackupArchiveService.ExportArchive(jsonPath, settings, srcConfigDir);
            var fromJson = BackupArchiveService.ImportArchiveOrJson(jsonPath, dstConfigDir);
            Assert.NotNull(fromJson);
            Assert.Equal("项目待办", fromJson!.Fences[0].Title);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void BackupArchiveService_RollingDailyBackupKeepsLatest7WithoutDeletingManualFiles()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"OF_RollingBackup_{Guid.NewGuid():N}");
        string configDir = Path.Combine(tempRoot, "cfg");
        string backupDir = Path.Combine(tempRoot, "backups");
        Directory.CreateDirectory(configDir);
        Directory.CreateDirectory(backupDir);

        try
        {
            var settings = new AppSettings { EnableAutoBackup = true };
            string manualPath = Path.Combine(backupDir, "manual-snapshot.ofbackup");
            File.WriteAllText(manualPath, "keep-me");

            for (int day = 1; day <= 10; day++)
            {
                var dt = new DateTime(2026, 12, day, 10, 0, 0);
                Assert.True(BackupArchiveService.TryWriteDailyAutoBackup(settings, configDir, backupDir, dt));
                // 同一天不重复生成
                Assert.False(BackupArchiveService.TryWriteDailyAutoBackup(settings, configDir, backupDir, dt));
            }

            var autoFiles = Directory.GetFiles(backupDir, "auto-backup-*.ofbackup")
                .Select(Path.GetFileName)
                .OrderBy(n => n)
                .ToArray();

            Assert.Equal(7, autoFiles.Length);
            Assert.Equal("auto-backup-2026-12-04.ofbackup", autoFiles[0]);
            Assert.Equal("auto-backup-2026-12-10.ofbackup", autoFiles[^1]);
            Assert.True(File.Exists(manualPath));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void BackupArchiveService_SnapshotBackupRemainsImmuneToSubsequentUiMutations()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"OF_SnapshotBackup_{Guid.NewGuid():N}");
        string configDir = Path.Combine(tempRoot, "cfg");
        string backupDir = Path.Combine(tempRoot, "backups");
        string restoreDir = Path.Combine(tempRoot, "restore");
        Directory.CreateDirectory(configDir);
        Directory.CreateDirectory(backupDir);

        try
        {
            string assetsDir = Path.Combine(configDir, "memo-assets", "m1");
            Directory.CreateDirectory(assetsDir);
            File.WriteAllBytes(Path.Combine(assetsDir, "snap.png"), [0x89, 0x50, 0x4E, 0x47, 9, 9]);

            var settings = new AppSettings
            {
                EnableAutoBackup = true,
                Fences =
                [
                    new FenceData
                    {
                        Id = "m1",
                        Title = "初始标题",
                        Kind = FenceKind.Memo,
                        MemoAttachments = [new MemoAttachment { FileName = "snap.png" }]
                    }
                ]
            };

            byte[] immutableJson = ConfigFileStore.SerializeToUtf8Bytes(settings);
            var immutableRefs = BackupArchiveService.CaptureMemoAssetRefs(settings);

            // 模拟 UI 线程随后立即清空 Fences 与附件集合
            settings.Fences.Clear();

            var dt = new DateTime(2026, 12, 11, 9, 0, 0);
            Assert.True(BackupArchiveService.TryEnsureDailyAutoBackupFromSnapshot(
                immutableJson, immutableRefs, true, configDir, backupDir, dt, out bool createdNew));
            Assert.True(createdNew);

            string archivePath = Path.Combine(backupDir, "auto-backup-2026-12-11.ofbackup");
            var restored = BackupArchiveService.ImportArchiveOrJson(archivePath, restoreDir);
            Assert.NotNull(restored);
            Assert.Single(restored!.Fences);
            Assert.Equal("初始标题", restored.Fences[0].Title);
            Assert.True(File.Exists(Path.Combine(restoreDir, "memo-assets", "m1", "snap.png")));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { /* ignore */ }
        }
    }
}
