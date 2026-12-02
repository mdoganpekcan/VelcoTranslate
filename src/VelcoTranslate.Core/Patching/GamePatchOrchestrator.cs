using VelcoTranslate.Core.Diagnostics;
using VelcoTranslate.Core.Patching.Fonts;
using VelcoTranslate.Core.Patching.Handlers;
using VelcoTranslate.Core.Patching.Models;
using VelcoTranslate.Core.Patching.Unity;
using VelcoTranslate.Core.Text;
using VelcoTranslate.Core.Translation;

namespace VelcoTranslate.Core.Patching;

public sealed record GameAnalysisResult(
    AntiCheatScanResult AntiCheat,
    GameDetectionResult Detection,
    bool HasActiveBackup,
    UnityGameInfo? UnityInfo = null,
    GameFontAnalysis? FontAnalysis = null);

public sealed record PatchRunResult(
    bool Success,
    string Message,
    int TranslatedCount,
    int CachedCount,
    int FallbackCount,
    int InjectedCount,
    bool BlockedByAntiCheat,
    int PatchedFontCount = 0);

public sealed class GamePatchOrchestrator
{
    private readonly IReadOnlyList<IGamePatchHandler> _handlers;
    private readonly AntiCheatScanner _antiCheatScanner = new();
    private readonly BackupManager _backupManager = new();
    private readonly BatchTranslationService _batchTranslationService = new();
    private readonly UnityGameInspector _unityInspector = new();
    private readonly GameFontInspector _fontInspector = new();
    private readonly GameFontPatcher _fontPatcher;

    public GamePatchOrchestrator(IEnumerable<IGamePatchHandler>? handlers = null)
    {
        IEnumerable<IGamePatchHandler> source = handlers ?? [new FrozenbyteHandler(), new RpgMakerJsonHandler(), new RenPyScriptHandler(), new CryEnginePakHandler(), new UnityAutoTranslatorHandler(), new UnrealEngine3IntHandler(), new UnrealLocresHandler(), new GenericTextHandler()];
        _handlers = source
            .Where(h => h is not null)
            .OrderByDescending(h => h.Priority)
            .ToList();
        _fontPatcher = new GameFontPatcher(_backupManager);
    }

    public GameAnalysisResult AnalyzeGame(string gameDirectory)
    {
        AntiCheatScanResult antiCheat = _antiCheatScanner.Scan(gameDirectory);
        (_, GameDetectionResult detection) = DetectBestHandler(gameDirectory);
        bool hasActiveBackup = _backupManager.HasActiveBackup(gameDirectory);
        UnityGameInfo unityInfo = _unityInspector.Inspect(gameDirectory);
        GameFontAnalysis fontAnalysis = _fontInspector.Inspect(gameDirectory, detection.EngineName);

        string sampleFiles = string.Join(", ", detection.TargetFiles.Take(20));
        Log.Info("PATCHER", $"[TRACE][PATCHER] AnalyzeGame dir='{gameDirectory}' antiCheat={antiCheat.IsDetected}({antiCheat.MatchedSignature}) detected={detection.IsDetected} engine='{detection.EngineName}' entries={detection.EstimatedEntries} filesCount={detection.TargetFiles.Count} hasBackup={hasActiveBackup} unity={unityInfo.IsUnityGame}({unityInfo.Backend}/{unityInfo.Architecture}) fontMode={fontAnalysis.RecommendedMode} missingFonts={fontAnalysis.MissingTurkishFontCount} bitmapFonts={fontAnalysis.BitmapFontCount} files=[{sampleFiles}]");

        return new GameAnalysisResult(antiCheat, detection, hasActiveBackup, unityInfo, fontAnalysis);
    }

    public async Task<PatchRunResult> ApplyPatchAsync(
        string gameDirectory,
        ITranslationProvider provider,
        PatchOptions options,
        GameGlossary? glossary = null,
        IReadOnlyList<string>? manualFiles = null,
        string? customCacheDbPath = null,
        IProgress<PatchProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(options);

        return await Task.Run(async () =>
        {
            if (!Directory.Exists(gameDirectory))
            {
                return new PatchRunResult(
                    Success: false,
                    Message: "Game directory does not exist.",
                    TranslatedCount: 0,
                    CachedCount: 0,
                    FallbackCount: 0,
                    InjectedCount: 0,
                    BlockedByAntiCheat: false);
            }

            ct.ThrowIfCancellationRequested();

            // 1. Fail-closed Anti-Cheat scan before any disk writes or extraction.
            AntiCheatScanResult antiCheat = _antiCheatScanner.Scan(gameDirectory);
            if (antiCheat.IsDetected)
            {
                return new PatchRunResult(
                    Success: false,
                    Message: $"Patching blocked: Anti-Cheat signature detected ({antiCheat.MatchedSignature}).",
                    TranslatedCount: 0,
                    CachedCount: 0,
                    FallbackCount: 0,
                    InjectedCount: 0,
                    BlockedByAntiCheat: true);
            }

            // 2. Select handler (manual file list vs. automatic highest-priority detection).
            bool hasManualFiles = manualFiles is { Count: > 0 };
            IGamePatchHandler? handler = SelectHandler(gameDirectory, hasManualFiles ? manualFiles : null);
            if (handler is null)
            {
                return new PatchRunResult(
                    Success: false,
                    Message: "No supported game localization files were detected.",
                    TranslatedCount: 0,
                    CachedCount: 0,
                    FallbackCount: 0,
                    InjectedCount: 0,
                    BlockedByAntiCheat: false);
            }

            // 3. Extract translatable entries.
            ct.ThrowIfCancellationRequested();
            progress?.Report(new PatchProgress(0, 0, 0, 0, "Extracting", $"Extracting entries using {handler.EngineName}..."));

            IReadOnlyList<string>? explicitFiles = hasManualFiles ? manualFiles : null;
            IReadOnlyList<PatchEntry> entries = handler.Extract(gameDirectory, explicitFiles);
            Log.Info("PATCHER", $"[TRACE][PATCHER] ApplyPatch handler='{handler.EngineName}' provider='{provider.Name}' manualFiles={explicitFiles?.Count ?? 0} extractedEntries={entries.Count}");
            foreach (var sample in entries.Take(5))
            {
                string preview = sample.SourceText.Length > 60 ? sample.SourceText[..60] + "..." : sample.SourceText;
                Log.Info("PATCHER", $"[TRACE][PATCHER] SampleEntry file='{sample.RelativeFilePath}' key='{sample.Key}' text='{preview.Replace("\r", "\\r").Replace("\n", "\\n")}'");
            }

            if (entries.Count == 0)
            {
                return new PatchRunResult(
                    Success: false,
                    Message: "No translatable text entries were found.",
                    TranslatedCount: 0,
                    CachedCount: 0,
                    FallbackCount: 0,
                    InjectedCount: 0,
                    BlockedByAntiCheat: false);
            }

            // 4. Translate entries with persistent SQLite cache (cancellation here leaves game files untouched).
            ct.ThrowIfCancellationRequested();
            string cachePath = string.IsNullOrWhiteSpace(customCacheDbPath)
                ? SqlitePatchCache.GetDefaultDatabasePath(gameDirectory)
                : customCacheDbPath;

            BatchTranslationSummary summary;
            using (var cache = new SqlitePatchCache(cachePath))
            {
                summary = await _batchTranslationService
                    .TranslateEntriesAsync(entries, provider, cache, glossary, options, progress, ct)
                    .ConfigureAwait(false);
            }

            if (!string.IsNullOrWhiteSpace(summary.FatalError))
            {
                return new PatchRunResult(
                    Success: false,
                    Message: summary.FatalError,
                    TranslatedCount: summary.NewlyTranslated,
                    CachedCount: summary.CachedHits,
                    FallbackCount: summary.FallbackCount,
                    InjectedCount: 0,
                    BlockedByAntiCheat: false);
            }

            if ((summary.NewlyTranslated == 0 && summary.CachedHits == 0) ||
                (summary.NewlyTranslated == 0 && summary.FallbackCount > summary.CachedHits))
            {
                return new PatchRunResult(
                    Success: false,
                    Message: $"Çeviri başarısız oldu ({summary.FallbackCount} metin çevrilemedi, {summary.CachedHits} önbellek). Orijinal oyun dosyalarına dokunulmadı.",
                    TranslatedCount: 0,
                    CachedCount: summary.CachedHits,
                    FallbackCount: summary.FallbackCount,
                    InjectedCount: 0,
                    BlockedByAntiCheat: false);
            }

            // 5. Back up target files right before injection.
            ct.ThrowIfCancellationRequested();
            List<string> targetFiles = entries
                .Select(e => e.RelativeFilePath)
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (targetFiles.Count > 0)
            {
                Log.Info("PATCHER", $"[TRACE][PATCHER] BackingUp count={targetFiles.Count} files=[{string.Join(", ", targetFiles.Take(20))}]");
                progress?.Report(new PatchProgress(
                    summary.TotalEntries,
                    summary.TotalEntries,
                    summary.CachedHits,
                    summary.FallbackCount,
                    "Backup",
                    $"Backing up {targetFiles.Count} file(s)..."));

                _backupManager.BackupFiles(gameDirectory, targetFiles);
            }

            // 6. Inject translated entries into target files.
            progress?.Report(new PatchProgress(
                summary.TotalEntries,
                summary.TotalEntries,
                summary.CachedHits,
                summary.FallbackCount,
                "Injecting",
                $"Injecting translations using {handler.EngineName}..."));

            int injectedCount = handler.Inject(gameDirectory, summary.TranslationsByKey, explicitFiles);

            // 7. Optionally patch missing Turkish vector fonts with automatic backup.
            int patchedFontCount = 0;
            if (options.PatchMissingTurkishFonts && !antiCheat.IsDetected)
            {
                GameFontAnalysis fontAnalysis = _fontInspector.Inspect(gameDirectory, handler.EngineName);
                if (fontAnalysis.MissingTurkishFontCount > 0)
                {
                    progress?.Report(new PatchProgress(
                        summary.TotalEntries,
                        summary.TotalEntries,
                        summary.CachedHits,
                        summary.FallbackCount,
                        "FontPatch",
                        $"Patching {fontAnalysis.MissingTurkishFontCount} font(s) for Turkish support..."));

                    FontPatchResult fontResult = _fontPatcher.PatchMissingTurkishFonts(gameDirectory, fontAnalysis.VectorFonts);
                    patchedFontCount = fontResult.PatchedCount;
                    Log.Info("PATCHER", $"[TRACE][PATCHER] PatchMissingTurkishFonts patched={fontResult.PatchedCount} skipped={fontResult.SkippedCount} msg='{fontResult.Message}'");
                }
            }

            string doneMessage = patchedFontCount > 0
                ? $"Patched {injectedCount} entries across {targetFiles.Count} file(s) and updated {patchedFontCount} font(s)."
                : $"Patched {injectedCount} entries across {targetFiles.Count} file(s).";

            progress?.Report(new PatchProgress(
                summary.TotalEntries,
                summary.TotalEntries,
                summary.CachedHits,
                summary.FallbackCount,
                "Done",
                doneMessage));

            return new PatchRunResult(
                Success: true,
                Message: $"Successfully patched {injectedCount} entries using {handler.EngineName}.",
                TranslatedCount: summary.NewlyTranslated,
                CachedCount: summary.CachedHits,
                FallbackCount: summary.FallbackCount,
                InjectedCount: injectedCount,
                BlockedByAntiCheat: false,
                PatchedFontCount: patchedFontCount);
        }, ct).ConfigureAwait(false);
    }

    public RestoreResult RestoreGame(string gameDirectory) =>
        _backupManager.RestoreAll(gameDirectory);

    private IGamePatchHandler? SelectHandler(string gameDirectory, IReadOnlyList<string>? manualFiles)
    {
        if (manualFiles is { Count: > 0 })
        {
            bool Has(string ext) => manualFiles.Any(f => !string.IsNullOrWhiteSpace(f) && f.EndsWith(ext, StringComparison.OrdinalIgnoreCase));

            if (Has(".fbz"))
            {
                return _handlers.OfType<FrozenbyteHandler>().FirstOrDefault() ?? _handlers.FirstOrDefault();
            }

            if (Has(".pak"))
            {
                return _handlers.OfType<CryEnginePakHandler>().FirstOrDefault() ?? _handlers.FirstOrDefault();
            }

            if (Has(".int"))
            {
                return _handlers.OfType<UnrealEngine3IntHandler>().FirstOrDefault() ?? _handlers.FirstOrDefault();
            }

            if (Has(".locres"))
            {
                return _handlers.OfType<UnrealLocresHandler>().FirstOrDefault() ?? _handlers.FirstOrDefault();
            }

            return _handlers.OfType<GenericTextHandler>().FirstOrDefault()
                ?? _handlers.FirstOrDefault();
        }

        (IGamePatchHandler? detectedHandler, _) = DetectBestHandler(gameDirectory);
        return detectedHandler;
    }

    private (IGamePatchHandler? Handler, GameDetectionResult Detection) DetectBestHandler(string gameDirectory)
    {
        string? guidance = null;
        if (!string.IsNullOrWhiteSpace(gameDirectory) && Directory.Exists(gameDirectory))
        {
            foreach (IGamePatchHandler handler in _handlers)
            {
                GameDetectionResult result = handler.Detect(gameDirectory);
                if (result.IsDetected)
                {
                    return (handler, result);
                }

                if (handler is UnityAutoTranslatorHandler &&
                    string.Equals(result.Summary, UnityAutoTranslatorHandler.MissingXUnitySummary, StringComparison.Ordinal))
                {
                    guidance = result.Summary;
                }
            }
        }

        return (null, new GameDetectionResult(
            IsDetected: false,
            EngineName: "Unknown",
            Summary: guidance ?? "No supported game files detected.",
            EstimatedEntries: 0,
            TargetFiles: Array.Empty<string>()));
    }
}

