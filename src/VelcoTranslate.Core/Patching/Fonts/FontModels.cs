namespace VelcoTranslate.Core.Patching.Fonts;

public enum FontStyleCategory
{
    SansSerif,
    Serif,
    Monospace,
    BoldSans
}

public enum FontCompatibilityMode
{
    Unknown,
    VectorTurkishReady,
    VectorMissingTurkish,
    BitmapLegacyAsciiRecommended
}

public sealed record FontGlyphReport(
    string RelativePath,
    bool IsReadable,
    bool SupportsAllTurkishGlyphs,
    IReadOnlyList<char> MissingTurkishGlyphs,
    FontStyleCategory StyleCategory);

public sealed record GameFontAnalysis(
    FontCompatibilityMode RecommendedMode,
    IReadOnlyList<FontGlyphReport> VectorFonts,
    int BitmapFontCount,
    string Summary)
{
    public int MissingTurkishFontCount => VectorFonts.Count(f => f.IsReadable && !f.SupportsAllTurkishGlyphs);
}

public sealed record FontPatchResult(
    int PatchedCount,
    int SkippedCount,
    IReadOnlyList<string> PatchedFiles,
    string Message);
