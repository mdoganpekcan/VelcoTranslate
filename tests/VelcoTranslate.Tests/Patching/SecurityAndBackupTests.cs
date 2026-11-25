using System.IO;
using VelcoTranslate.Core.Patching;

namespace VelcoTranslate.Tests.Patching;

public class SecurityAndBackupTests : IDisposable
{
    private readonly string _tempDir;

    public SecurityAndBackupTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "vt_sec_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void AntiCheatScanner_DetectsKnownDllInSubdirectory()
    {
        string sub = Path.Combine(_tempDir, "EasyAntiCheat");
        Directory.CreateDirectory(sub);
        File.WriteAllText(Path.Combine(sub, "EasyAntiCheat_x64.dll"), "stub");

        var result = new AntiCheatScanner().Scan(_tempDir);

        Assert.True(result.IsDetected);
        Assert.NotNull(result.MatchedSignature);
        Assert.NotNull(result.MatchedPath);
    }

    [Fact]
    public void AntiCheatScanner_ReturnsClean_ForSafeGameDirectory()
    {
        File.WriteAllText(Path.Combine(_tempDir, "Data1.fbz"), "zip");
        var result = new AntiCheatScanner().Scan(_tempDir);
        Assert.False(result.IsDetected);
    }

    [Fact]
    public void AntiCheatScanner_RespectsMaxDepth_AndHandlesMissingDirectory()
    {
        var scanner = new AntiCheatScanner();

        var missingResult = scanner.Scan(Path.Combine(_tempDir, "does_not_exist"));
        Assert.False(missingResult.IsDetected);
        Assert.Null(missingResult.MatchedSignature);
        Assert.Null(missingResult.MatchedPath);

        string deepDir = Path.Combine(_tempDir, "a", "b", "c");
        Directory.CreateDirectory(deepDir);
        File.WriteAllText(Path.Combine(deepDir, "vgk.sys"), "stub");

        Assert.False(scanner.Scan(_tempDir, maxDepth: 1).IsDetected);
        Assert.True(scanner.Scan(_tempDir, maxDepth: 4).IsDetected);
    }

    [Fact]
    public void BackupManager_CreatesBackupAndRestoresOriginalContent()
    {
        string rel = Path.Combine("data", "locale.txt");
        string full = Path.Combine(_tempDir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, "ORIGINAL_CONTENT");

        var mgr = new BackupManager();
        var manifest = mgr.BackupFiles(_tempDir, new[] { rel });

        Assert.True(mgr.HasActiveBackup(_tempDir));
        Assert.Single(manifest.Files);
        Assert.True(File.Exists(full + BackupManager.BackupExtension));

        // Simulate patching
        File.WriteAllText(full, "PATCHED_CONTENT");

        // Re-backing up an already-patched game must NOT overwrite original .velcobak
        mgr.BackupFiles(_tempDir, new[] { rel });
        Assert.Equal("ORIGINAL_CONTENT", File.ReadAllText(full + BackupManager.BackupExtension));

        var restore = mgr.RestoreAll(_tempDir);
        Assert.True(restore.Success);
        Assert.Equal(1, restore.RestoredCount);
        Assert.Equal("ORIGINAL_CONTENT", File.ReadAllText(full));
        Assert.False(File.Exists(full + BackupManager.BackupExtension));
        Assert.False(mgr.HasActiveBackup(_tempDir));
    }

    [Fact]
    public void BackupManager_MergesNewFilesIntoExistingManifest_AndHandlesNoManifestRestore()
    {
        var mgr = new BackupManager();

        var noBackupRestore = mgr.RestoreAll(_tempDir);
        Assert.False(noBackupRestore.Success);
        Assert.Equal(0, noBackupRestore.RestoredCount);
        Assert.NotNull(noBackupRestore.ErrorMessage);

        string rel1 = Path.Combine("data", "a.txt");
        string rel2 = Path.Combine("data", "b.txt");
        Directory.CreateDirectory(Path.Combine(_tempDir, "data"));
        File.WriteAllText(Path.Combine(_tempDir, rel1), "A_ORIG");
        File.WriteAllText(Path.Combine(_tempDir, rel2), "B_ORIG");

        var m1 = mgr.BackupFiles(_tempDir, new[] { rel1 });
        Assert.Single(m1.Files);
        Assert.False(string.IsNullOrWhiteSpace(m1.Files[0].OriginalSha256));

        var m2 = mgr.BackupFiles(_tempDir, new[] { rel2 });
        Assert.Equal(2, m2.Files.Count);

        File.WriteAllText(Path.Combine(_tempDir, rel1), "A_PATCHED");
        File.WriteAllText(Path.Combine(_tempDir, rel2), "B_PATCHED");

        var restore = mgr.RestoreAll(_tempDir);
        Assert.True(restore.Success);
        Assert.Equal(2, restore.RestoredCount);
        Assert.Equal("A_ORIG", File.ReadAllText(Path.Combine(_tempDir, rel1)));
        Assert.Equal("B_ORIG", File.ReadAllText(Path.Combine(_tempDir, rel2)));
        Assert.False(mgr.HasActiveBackup(_tempDir));
    }
}
