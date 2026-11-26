using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Patching;
using VelcoTranslate.Core.Patching.Fonts;
using VelcoTranslate.Core.Patching.Models;
using VelcoTranslate.Core.Patching.Unity;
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
        public int CallCount { get; private set; }

        public Task<TranslationResult> TranslateAsync(string text, string sourceLanguage, string targetLanguage, CancellationToken ct = default)
        {
            CallCount++;
            return Task.FromResult(new TranslationResult(text, "TR_" + text, Name, 1, false, true));
        }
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

    [Fact]
    public async Task ApplyPatchAsync_AutoDetectsHighestPriorityHandlerAndResumesFromCache()
    {
        string fbzPath = Path.Combine(_tempDir, "data1.fbz");
        const string originalLocaleContent = "SUB_1 = \"Hello Commander\"";
        using (var zip = ZipFile.Open(fbzPath, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("data/locale/en/subtitles.txt");
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            writer.Write(originalLocaleContent);
        }

        string jsonFile = Path.Combine(_tempDir, "en.json");
        const string originalJson = """{"hello":"Hello"}""";
        File.WriteAllText(jsonFile, originalJson);

        var provider = new StubProvider();
        var orch = new GamePatchOrchestrator();

        // First run with manualFiles: null -> FrozenbyteHandler (Priority 100) must beat GenericTextHandler (Priority 10).
        var firstRun = await orch.ApplyPatchAsync(
            _tempDir,
            provider,
            new PatchOptions(ApplyTurkishPostEdit: false),
            manualFiles: null,
            customCacheDbPath: _cacheDb);

        Assert.True(firstRun.Success);
        Assert.False(firstRun.BlockedByAntiCheat);
        Assert.Contains("Frozenbyte", firstRun.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, firstRun.InjectedCount);
        Assert.Equal(1, firstRun.TranslatedCount);
        Assert.Equal(0, firstRun.CachedCount);
        Assert.Equal(1, provider.CallCount);
        Assert.Contains("TR_Hello Commander", ReadZipEntryText(fbzPath, "data/locale/en/subtitles.txt"));
        Assert.Equal(originalJson, File.ReadAllText(jsonFile));

        // Restore restores the original .fbz archive.
        var restore = orch.RestoreGame(_tempDir);
        Assert.True(restore.Success);
        Assert.Equal(1, restore.RestoredCount);
        Assert.Equal(originalLocaleContent, ReadZipEntryText(fbzPath, "data/locale/en/subtitles.txt"));

        // Second run with the same SQLite cache -> served from cache without calling the provider.
        var secondRun = await orch.ApplyPatchAsync(
            _tempDir,
            provider,
            new PatchOptions(ApplyTurkishPostEdit: false),
            manualFiles: null,
            customCacheDbPath: _cacheDb);

        Assert.True(secondRun.Success);
        Assert.False(secondRun.BlockedByAntiCheat);
        Assert.Equal(1, secondRun.InjectedCount);
        Assert.True(secondRun.CachedCount > 0);
        Assert.Equal(0, secondRun.TranslatedCount);
        Assert.Equal(1, provider.CallCount);
        Assert.Contains("TR_Hello Commander", ReadZipEntryText(fbzPath, "data/locale/en/subtitles.txt"));
    }

    private static string ReadZipEntryText(string archivePath, string entryPath)
    {
        using var zip = ZipFile.OpenRead(archivePath);
        var entry = zip.GetEntry(entryPath);
        Assert.NotNull(entry);
        using var reader = new StreamReader(entry!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private sealed class AlwaysFailingProvider(string errorMessage) : ITranslationProvider
    {
        public string Name => "AlwaysFail";
        public int CallCount { get; private set; }

        public Task<TranslationResult> TranslateAsync(string text, string sourceLanguage, string targetLanguage, CancellationToken ct = default)
        {
            CallCount++;
            return Task.FromResult(TranslationResult.Failed(text, Name, errorMessage));
        }
    }

    [Fact]
    public async Task ApplyPatchAsync_ReturnsFailureWithNoBackupsAndUntouchedFile_WhenZeroStringsTranslated()
    {
        string jsonFile = Path.Combine(_tempDir, "en.json");
        const string originalContent = """{"play":"Play","quit":"Quit"}""";
        File.WriteAllText(jsonFile, originalContent);

        var provider = new AlwaysFailingProvider("HTTP 401 Unauthorized - API key missing");
        var orch = new GamePatchOrchestrator();
        var result = await orch.ApplyPatchAsync(
            _tempDir,
            provider,
            new PatchOptions(ApplyTurkishPostEdit: false),
            manualFiles: new[] { "en.json" },
            customCacheDbPath: _cacheDb);

        Assert.False(result.Success);
        Assert.False(result.BlockedByAntiCheat);
        Assert.Equal(0, result.TranslatedCount);
        Assert.Equal(0, result.CachedCount);
        Assert.Equal(0, result.InjectedCount);
        Assert.Equal(1, provider.CallCount);
        Assert.Contains("401", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(jsonFile + BackupManager.BackupExtension));
        Assert.False(File.Exists(Path.Combine(_tempDir, BackupManager.ManifestFileName)));
        Assert.Equal(originalContent, File.ReadAllText(jsonFile));
    }

    [Fact]
    public async Task ApplyPatchAsync_ReturnsFailureWithNoBackups_WhenAllEntriesMissDeterministically()
    {
        string jsonFile = Path.Combine(_tempDir, "en.json");
        const string originalContent = """{"play":"Unmatched Phrase"}""";
        File.WriteAllText(jsonFile, originalContent);

        var provider = new AlwaysFailingProvider("Sözlükte bulunamadı");
        var orch = new GamePatchOrchestrator();
        var result = await orch.ApplyPatchAsync(
            _tempDir,
            provider,
            new PatchOptions(ApplyTurkishPostEdit: false),
            manualFiles: new[] { "en.json" },
            customCacheDbPath: _cacheDb);

        Assert.False(result.Success);
        Assert.False(result.BlockedByAntiCheat);
        Assert.Equal(0, result.TranslatedCount);
        Assert.Equal(0, result.CachedCount);
        Assert.Equal(0, result.InjectedCount);
        Assert.Equal(1, result.FallbackCount);
        Assert.False(File.Exists(jsonFile + BackupManager.BackupExtension));
        Assert.False(File.Exists(Path.Combine(_tempDir, BackupManager.ManifestFileName)));
        Assert.Equal(originalContent, File.ReadAllText(jsonFile));
    }

    [Fact]
    public void AnalyzeGame_PopulatesUnityInfo_ForSyntheticUnityMonoX64Folder()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "TestGame_Data", "Managed"));
        WriteMinimalPe(Path.Combine(_tempDir, "UnityPlayer.dll"), 0x8664);

        var orch = new GamePatchOrchestrator();
        GameAnalysisResult analysis = orch.AnalyzeGame(_tempDir);

        Assert.NotNull(analysis.UnityInfo);
        Assert.True(analysis.UnityInfo!.IsUnityGame);
        Assert.Equal(UnityScriptingBackend.Mono, analysis.UnityInfo.Backend);
        Assert.Equal(UnityArchitecture.X64, analysis.UnityInfo.Architecture);
        Assert.False(analysis.UnityInfo.IsBepInExInstalled);
        Assert.False(analysis.UnityInfo.IsXUnityInstalled);
        Assert.False(analysis.UnityInfo.HasVelcoInstallManifest);
    }

    private static void WriteMinimalPe(string path, ushort machine)
    {
        byte[] bytes = new byte[0x80];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(0x3C, 4), 0x40);
        bytes[0x40] = (byte)'P';
        bytes[0x41] = (byte)'E';
        bytes[0x42] = 0;
        bytes[0x43] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x44, 2), machine);
        File.WriteAllBytes(path, bytes);
    }

    [Fact]
    public void AnalyzeGame_PopulatesFontAnalysisAsBitmapLegacyAsciiRecommended_ForSyntheticFrozenbyteFolder()
    {
        string fbzPath = Path.Combine(_tempDir, "data1.fbz");
        using (var zip = ZipFile.Open(fbzPath, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("data/locale/en/subtitles.txt");
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            writer.Write("SUB_1 = \"Hello\"");
        }

        var orch = new GamePatchOrchestrator();
        GameAnalysisResult analysis = orch.AnalyzeGame(_tempDir);

        Assert.NotNull(analysis.FontAnalysis);
        Assert.Equal(FontCompatibilityMode.BitmapLegacyAsciiRecommended, analysis.FontAnalysis!.RecommendedMode);
    }

    [Fact]
    public void AnalyzeGame_PopulatesFontAnalysisAsVectorMissingTurkish_ForAsciiOnlyTrueTypeFont()
    {
        string fontsDir = Path.Combine(_tempDir, "fonts");
        Directory.CreateDirectory(fontsDir);
        File.WriteAllBytes(Path.Combine(fontsDir, "ui.ttf"), BuildAsciiOnlyTrueTypeFont());

        var orch = new GamePatchOrchestrator();
        GameAnalysisResult analysis = orch.AnalyzeGame(_tempDir);

        Assert.NotNull(analysis.FontAnalysis);
        Assert.Equal(FontCompatibilityMode.VectorMissingTurkish, analysis.FontAnalysis!.RecommendedMode);
        Assert.Equal(1, analysis.FontAnalysis.MissingTurkishFontCount);
    }

    private static byte[] BuildAsciiOnlyTrueTypeFont()
    {
        var segments = new List<(ushort Start, ushort End, short Delta)>
        {
            (0x0020, 0x007E, 0),
            (0xFFFF, 0xFFFF, 1)
        };

        int segCount = segments.Count;
        ushort segCountX2 = (ushort)(segCount * 2);
        int subtableLength = 16 + segCount * 8;
        byte[] cmapTable = new byte[4 + 8 + subtableLength];
        Span<byte> cmap = cmapTable;
        BinaryPrimitives.WriteUInt16BigEndian(cmap.Slice(0, 2), 0);
        BinaryPrimitives.WriteUInt16BigEndian(cmap.Slice(2, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(cmap.Slice(4, 2), 3);
        BinaryPrimitives.WriteUInt16BigEndian(cmap.Slice(6, 2), 1);
        BinaryPrimitives.WriteUInt32BigEndian(cmap.Slice(8, 4), 12);

        Span<byte> sub = cmap.Slice(12);
        BinaryPrimitives.WriteUInt16BigEndian(sub.Slice(0, 2), 4);
        BinaryPrimitives.WriteUInt16BigEndian(sub.Slice(2, 2), (ushort)subtableLength);
        BinaryPrimitives.WriteUInt16BigEndian(sub.Slice(6, 2), segCountX2);

        int endCodeBase = 14;
        int startCodeBase = 16 + 2 * segCount;
        int idDeltaBase = 16 + 4 * segCount;
        int idRangeOffsetBase = 16 + 6 * segCount;
        for (int i = 0; i < segCount; i++)
        {
            var (start, end, delta) = segments[i];
            BinaryPrimitives.WriteUInt16BigEndian(sub.Slice(endCodeBase + i * 2, 2), end);
            BinaryPrimitives.WriteUInt16BigEndian(sub.Slice(startCodeBase + i * 2, 2), start);
            BinaryPrimitives.WriteUInt16BigEndian(sub.Slice(idDeltaBase + i * 2, 2), unchecked((ushort)delta));
            BinaryPrimitives.WriteUInt16BigEndian(sub.Slice(idRangeOffsetBase + i * 2, 2), 0);
        }

        byte[] headTable = new byte[54];
        const int headerSize = 12;
        const int tableRecordSize = 16;
        const int numTables = 2;
        int cmapOffset = headerSize + numTables * tableRecordSize;
        int cmapPaddedLength = (cmapTable.Length + 3) & ~3;
        int headOffset = cmapOffset + cmapPaddedLength;
        int headPaddedLength = (headTable.Length + 3) & ~3;

        byte[] sfnt = new byte[headOffset + headPaddedLength];
        Span<byte> span = sfnt;
        BinaryPrimitives.WriteUInt32BigEndian(span.Slice(0, 4), 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(4, 2), numTables);
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(6, 2), 32);
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(8, 2), 1);

        BinaryPrimitives.WriteUInt32BigEndian(span.Slice(12, 4), 0x636D6170); // cmap
        BinaryPrimitives.WriteUInt32BigEndian(span.Slice(20, 4), (uint)cmapOffset);
        BinaryPrimitives.WriteUInt32BigEndian(span.Slice(24, 4), (uint)cmapTable.Length);

        BinaryPrimitives.WriteUInt32BigEndian(span.Slice(28, 4), 0x68656164); // head
        BinaryPrimitives.WriteUInt32BigEndian(span.Slice(36, 4), (uint)headOffset);
        BinaryPrimitives.WriteUInt32BigEndian(span.Slice(40, 4), (uint)headTable.Length);

        cmapTable.CopyTo(span.Slice(cmapOffset, cmapTable.Length));
        headTable.CopyTo(span.Slice(headOffset, headTable.Length));
        return sfnt;
    }
}
