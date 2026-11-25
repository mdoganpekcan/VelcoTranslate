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
        string sub = Path.Combine(_tempDir, "bin");
        Directory.CreateDirectory(sub);
        string dllPath = Path.Combine(sub, "EasyAntiCheat_x64.dll");
        File.WriteAllText(dllPath, "stub");

        var result = new AntiCheatScanner().Scan(_tempDir);

        Assert.True(result.IsDetected);
        Assert.Equal("easyanticheat_x64.dll", result.MatchedSignature);
        Assert.Equal(dllPath, result.MatchedPath);
    }

    [Fact]
    public void AntiCheatScanner_ReturnsClean_ForSafeGameDirectory()
    {
        File.WriteAllText(Path.Combine(_tempDir, "Data1.fbz"), "zip");
        var result = new AntiCheatScanner().Scan(_tempDir);
        Assert.False(result.IsDetected);
    }

    [Fact]
    public void AntiCheatScanner_IgnoresNonBinaryAssetContainingRicochet()
    {
        string audioDir = Path.Combine(_tempDir, "audio", "sfx");
        Directory.CreateDirectory(audioDir);
        File.WriteAllText(Path.Combine(audioDir, "bullet_ricochet.wav"), "riff");

        var scanner = new AntiCheatScanner();
        Assert.False(scanner.Scan(_tempDir).IsDetected);

        string sysPath = Path.Combine(_tempDir, "ricochet_driver.sys");
        File.WriteAllText(sysPath, "stub");
        var detected = scanner.Scan(_tempDir);
        Assert.True(detected.IsDetected);
        Assert.Equal("ricochet", detected.MatchedSignature);
        Assert.Equal(sysPath, detected.MatchedPath);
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
    public void AntiCheatScanner_DetectsTencentAceInDeltaForceLayoutAndIgnoresNonBinaryAceAssets()
    {
        var scanner = new AntiCheatScanner();

        // Non-binary assets containing ACE-related names must NOT false-positive.
        string moviesDir = Path.Combine(_tempDir, "Game", "DeltaForce", "Content", "Movies", "Main");
        Directory.CreateDirectory(moviesDir);
        File.WriteAllText(Path.Combine(moviesDir, "ModeHall_AceHunter.bin"), "video");
        File.WriteAllText(Path.Combine(moviesDir, "ACE-Base.dat"), "data");
        Assert.False(scanner.Scan(_tempDir).IsDetected);

        // Delta Force layout: Game/DeltaForce/Binaries/Win64/AntiCheatExpert (depth 5 directory)
        string aceDir = Path.Combine(_tempDir, "Game", "DeltaForce", "Binaries", "Win64", "AntiCheatExpert");
        Directory.CreateDirectory(aceDir);
        File.WriteAllText(Path.Combine(aceDir, "ACE-BASE.sys"), "stub");
        File.WriteAllText(Path.Combine(aceDir, "SGuardAgent64.dll"), "stub");

        var detected = scanner.Scan(_tempDir);
        Assert.True(detected.IsDetected);
        Assert.Equal("anticheatexpert", detected.MatchedSignature);
        Assert.Equal(aceDir, detected.MatchedPath);
    }

    [Theory]
    [InlineData("ACE-BASE.sys", "ace-base")]
    [InlineData("ACE-IDW64.dll", "ace-idw64.dll")]
    [InlineData("ACE-Service64.exe", "ace-service64.exe")]
    [InlineData("SGuard64.exe", "sguard64")]
    [InlineData("SGuardSvc64.exe", "sguardsvc")]
    [InlineData("SGuardAgent64.dll", "sguardagent")]
    [InlineData("nProtect64.dll", "nprotect")]
    [InlineData("wellbia_guard.sys", "wellbia")]
    [InlineData("hyperion_ac.dll", "hyperion")]
    public void AntiCheatScanner_DetectsTencentAceAndCommonAntiCheatBinaries(string fileName, string expectedSignature)
    {
        string binDir = Path.Combine(_tempDir, "Game", "Binaries");
        Directory.CreateDirectory(binDir);
        string filePath = Path.Combine(binDir, fileName);
        File.WriteAllText(filePath, "stub");

        var result = new AntiCheatScanner().Scan(_tempDir);
        Assert.True(result.IsDetected);
        Assert.Equal(expectedSignature, result.MatchedSignature);
        Assert.Equal(filePath, result.MatchedPath);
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
    public void BackupManager_CanonicalizesAndDeduplicatesRelativePaths()
    {
        string full = Path.Combine(_tempDir, "data", "locale.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, "ORIG");

        var mgr = new BackupManager();
        var manifest = mgr.BackupFiles(_tempDir, new[] { "data\\locale.txt", "./data/locale.txt", "data/sub/../locale.txt" });

        Assert.Single(manifest.Files);
        Assert.Equal("data/locale.txt", manifest.Files[0].RelativePath);
        Assert.Equal("data/locale.txt" + BackupManager.BackupExtension, manifest.Files[0].BackupRelativePath);
    }

    [Fact]
    public void BackupManager_RejectsPathTraversal()
    {
        string outsideFile = Path.Combine(Path.GetDirectoryName(_tempDir)!, "outside_" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(outsideFile, "secret");
        try
        {
            var mgr = new BackupManager();
            Assert.Throws<InvalidOperationException>(() =>
                mgr.BackupFiles(_tempDir, new[] { Path.Combine("..", Path.GetFileName(outsideFile)) }));
        }
        finally
        {
            if (File.Exists(outsideFile)) File.Delete(outsideFile);
        }
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("not-valid-json")]
    public void BackupManager_HandlesCorruptedManifestInRestoreAndBackup(string badJson)
    {
        string rel = Path.Combine("data", "locale.txt");
        string full = Path.Combine(_tempDir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, "ORIG");

        string manifestPath = Path.Combine(_tempDir, BackupManager.ManifestFileName);
        File.WriteAllText(manifestPath, badJson);

        var mgr = new BackupManager();

        var restore = mgr.RestoreAll(_tempDir);
        Assert.False(restore.Success);
        Assert.Equal(0, restore.RestoredCount);
        Assert.Contains("corrupted", restore.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        Assert.Throws<InvalidDataException>(() => mgr.BackupFiles(_tempDir, new[] { rel }));
    }

    [Fact]
    public void BackupManager_PartialRestoreRetrySucceedsAfterLockReleased()
    {
        string rel1 = Path.Combine("data", "a.txt");
        string rel2 = Path.Combine("data", "b.txt");
        string full1 = Path.Combine(_tempDir, rel1);
        string full2 = Path.Combine(_tempDir, rel2);
        Directory.CreateDirectory(Path.GetDirectoryName(full1)!);
        File.WriteAllText(full1, "A_ORIG");
        File.WriteAllText(full2, "B_ORIG");

        var mgr = new BackupManager();
        mgr.BackupFiles(_tempDir, new[] { rel1, rel2 });

        File.WriteAllText(full1, "A_PATCHED");
        File.WriteAllText(full2, "B_PATCHED");

        // Hold an exclusive lock on file 2 to simulate partial restore failure
        using (var lockStream = new FileStream(full2, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var partial = mgr.RestoreAll(_tempDir);
            Assert.False(partial.Success);
            Assert.Equal(1, partial.RestoredCount);
            Assert.True(mgr.HasActiveBackup(_tempDir));
            Assert.True(File.Exists(full1 + BackupManager.BackupExtension));
            Assert.True(File.Exists(full2 + BackupManager.BackupExtension));
        }

        // Retry after lock is released must succeed cleanly and remove all backups + manifest
        var retry = mgr.RestoreAll(_tempDir);
        Assert.True(retry.Success);
        Assert.Equal(2, retry.RestoredCount);
        Assert.Equal("A_ORIG", File.ReadAllText(full1));
        Assert.Equal("B_ORIG", File.ReadAllText(full2));
        Assert.False(File.Exists(full1 + BackupManager.BackupExtension));
        Assert.False(File.Exists(full2 + BackupManager.BackupExtension));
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
