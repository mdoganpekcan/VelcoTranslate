namespace VelcoTranslate.Core.Patching.Models;

public sealed record PatchEntry(string Key, string SourceText, string RelativeFilePath);

public sealed record GameDetectionResult(
    bool IsDetected,
    string EngineName,
    string Summary,
    int EstimatedEntries,
    IReadOnlyList<string> TargetFiles);

public sealed record PatchProgress(
    int Completed,
    int Total,
    int CachedHits,
    int FallbackCount,
    string CurrentPhase,
    string LogMessage);

public sealed record PatchOptions(
    string SourceLanguage = "en",
    string TargetLanguage = "tr",
    bool ApplyTurkishPostEdit = true,
    bool ApplyAsciiFallback = false,
    int BatchSize = 25,
    bool PatchMissingTurkishFonts = false);

public sealed record BatchTranslationSummary(
    Dictionary<string, string> TranslationsByKey,
    int TotalEntries,
    int CachedHits,
    int NewlyTranslated,
    int FallbackCount,
    string? FatalError = null);
