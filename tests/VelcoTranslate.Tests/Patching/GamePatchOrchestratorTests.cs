using System.IO;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Patching;
using VelcoTranslate.Core.Patching.Models;
using VelcoTranslate.Core.Translation;

namespace VelcoTranslate.Tests.Patching;

public class GamePatchOrchestratorTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "vt_orch_" + Guid.NewGuid().ToString("N"));
    private readonly string _cacheDb = Path.Combine(Path.GetTempPath(), $"vt_orch_{Guid.NewGuid():N}.db");

    public GamePatchOrchestratorTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, true);
        }

        DeleteFileIfExists(_cacheDb);
        DeleteFileIfExists(_cacheDb + "-wal");
        DeleteFileIfExists(_cacheDb + "-shm");
    }

    private static void DeleteFileIfExists(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private sealed class StubProvider : ITranslationProvider
    {
        public string Name => "Stub";

        public Task<TranslationResult> TranslateAsync(string text, string sourceLanguage, string targetLanguage, CancellationToken ct = default)
            => Task.FromResult(new TranslationResult(text, "TR_" + text, Name, 1, false, true));
    }

    private sealed class CancellingProvider : ITranslationProvider
    {
        private readonly CancellationTokenSource _cts;

        public CancellingProvider(CancellationTokenSource cts) => _cts = cts;

        public string Name => "CancellingStub";

        public Task<TranslationResult> TranslateAsync(string text, string sourceLanguage, string targetLanguage, CancellationToken ct = default)
        {
            _cts.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new TranslationResult(text, "TR_" + text, Name, 1, false, true));
        }
    }

    [Fact]
    public async Task ApplyPatchAsync_FailsClosedWithZeroModifications_WhenAntiCheatPresent()
    {
        File.WriteAllText(Path.Combine(_tempDir, "EasyAntiCheat_x64.dll"), "ac");
        string jsonFile = Path.Combine(_tempDir, "en.json");
        File.WriteAllText(jsonFile, """{"hello":"Hello"}""");

        var orch = new GamePatchOrchestrator();
        var result = await orch.ApplyPatchAsync(
            _tempDir,
            new StubProvider(),
            new PatchOptions(),
            manualFiles: new[] { "en.json" },
            customCacheDbPath: _cacheDb);

        Assert.False(result.Success);
        Assert.True(result.BlockedByAntiCheat);
        Assert.False(File.Exists(jsonFile + BackupManager.BackupExtension));
        Assert.False(File.Exists(Path.Combine(_tempDir, BackupManager.ManifestFileName)));
        Assert.Equal("""{"hello":"Hello"}""", File.ReadAllText(jsonFile));
    }

    [Fact]
    public async Task ApplyPatchAndRestore_FullLifecycleSucceeds()
    {
        string jsonFile = Path.Combine(_tempDir, "en.json");
        File.WriteAllText(jsonFile, """{"start":"Start"}""");

        var orch = new GamePatchOrchestrator();
        var run = await orch.ApplyPatchAsync(
            _tempDir,
            new StubProvider(),
            new PatchOptions(ApplyTurkishPostEdit: false),
            manualFiles: new[] { "en.json" },
            customCacheDbPath: _cacheDb);

        Assert.True(run.Success);
        Assert.False(run.BlockedByAntiCheat);
        Assert.Equal(1, run.InjectedCount);
        Assert.Equal(1, run.TranslatedCount);
        Assert.Contains("TR_Start", File.ReadAllText(jsonFile));

        var analysisAfterPatch = orch.AnalyzeGame(_tempDir);
        Assert.True(analysisAfterPatch.HasActiveBackup);
        Assert.False(analysisAfterPatch.AntiCheat.IsDetected);
        Assert.True(analysisAfterPatch.Detection.IsDetected);

        var restore = orch.RestoreGame(_tempDir);
        Assert.True(restore.Success);
        Assert.Equal(1, restore.RestoredCount);
        Assert.Equal("""{"start":"Start"}""", File.ReadAllText(jsonFile));
        Assert.False(orch.AnalyzeGame(_tempDir).HasActiveBackup);
    }

    [Fact]
    public async Task ApplyPatchAsync_LeavesGameFilesAndBackupsUntouched_WhenCancelledDuringTranslation()
    {
        string jsonFile = Path.Combine(_tempDir, "en.json");
        const string originalContent = """{"play":"Play"}""";
        File.WriteAllText(jsonFile, originalContent);

        using var cts = new CancellationTokenSource();
        var orch = new GamePatchOrchestrator();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            orch.ApplyPatchAsync(
                _tempDir,
                new CancellingProvider(cts),
                new PatchOptions(ApplyTurkishPostEdit: false),
                manualFiles: new[] { "en.json" },
                customCacheDbPath: _cacheDb,
                ct: cts.Token));

        Assert.Equal(originalContent, File.ReadAllText(jsonFile));
        Assert.False(File.Exists(jsonFile + BackupManager.BackupExtension));
        Assert.False(File.Exists(Path.Combine(_tempDir, BackupManager.ManifestFileName)));
    }

    [Fact]
    public async Task ApplyPatchAsync_ReturnsCleanFailureWithNoBackups_WhenZeroEntriesExtracted()
    {
        string jsonFile = Path.Combine(_tempDir, "empty.json");
        File.WriteAllText(jsonFile, "{}");

        var orch = new GamePatchOrchestrator();
        var result = await orch.ApplyPatchAsync(
            _tempDir,
            new StubProvider(),
            new PatchOptions(),
            manualFiles: new[] { "empty.json" },
            customCacheDbPath: _cacheDb);

        Assert.False(result.Success);
        Assert.False(result.BlockedByAntiCheat);
        Assert.Equal(0, result.InjectedCount);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
        Assert.False(File.Exists(jsonFile + BackupManager.BackupExtension));
        Assert.False(File.Exists(Path.Combine(_tempDir, BackupManager.ManifestFileName)));
    }
}
