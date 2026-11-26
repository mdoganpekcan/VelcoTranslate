namespace VelcoTranslate.Core.Patching.Fonts;

/// <summary>
/// Scans a game directory for vector (.ttf/.otf) and legacy bitmap (.fnt/.bmf/.abc/.gfx)
/// fonts and determines Turkish glyph compatibility.
/// </summary>
public sealed class GameFontInspector
{
    private const int MaxWalkDepth = 6;

    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git",
        "BepInEx",
        "Saved",
        "Logs",
        "WebView2"
    };

    private static readonly HashSet<string> VectorExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ttf",
        ".otf"
    };

    private static readonly HashSet<string> BitmapExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".fnt",
        ".bmf",
        ".abc",
        ".gfx"
    };

    public GameFontAnalysis Inspect(string gameDirectory, string? detectedEngineName = null)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
        {
            return new GameFontAnalysis(
                FontCompatibilityMode.Unknown,
                Array.Empty<FontGlyphReport>(),
                0,
                "Game directory not found.");
        }

        string fullGameDir = Path.GetFullPath(gameDirectory);
        var vectorFonts = new List<FontGlyphReport>();
        int bitmapFontCount = 0;

        var queue = new Queue<(string Path, int Depth)>();
        queue.Enqueue((fullGameDir, 0));

        while (queue.Count > 0)
        {
            var (currentDir, depth) = queue.Dequeue();

            try
            {
                foreach (string filePath in Directory.EnumerateFiles(currentDir))
                {
                    if (IsReparsePoint(filePath))
                    {
                        continue;
                    }

                    string fileName = Path.GetFileName(filePath);
                    if (fileName.EndsWith(BackupManager.BackupExtension, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string ext = Path.GetExtension(fileName);
                    if (VectorExtensions.Contains(ext))
                    {
                        string relativePath = PatchFileSystem.NormalizeRelativePath(
                            Path.GetRelativePath(fullGameDir, filePath));
                        vectorFonts.Add(TrueTypeGlyphInspector.InspectFile(filePath, relativePath));
                    }
                    else if (BitmapExtensions.Contains(ext))
                    {
                        bitmapFontCount++;
                    }
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                // Skip inaccessible directories cleanly.
            }

            if (depth >= MaxWalkDepth)
            {
                continue;
            }

            try
            {
                foreach (string subDir in Directory.EnumerateDirectories(currentDir))
                {
                    if (IsReparsePoint(subDir))
                    {
                        continue;
                    }

                    string dirName = Path.GetFileName(subDir);
                    if (SkippedDirectories.Contains(dirName))
                    {
                        continue;
                    }

                    queue.Enqueue((subDir, depth + 1));
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                // Skip inaccessible directories cleanly.
            }
        }

        bool hasReadableVectorFonts = vectorFonts.Any(f => f.IsReadable);
        bool hasMissingTurkish = vectorFonts.Any(f => f.IsReadable && !f.SupportsAllTurkishGlyphs);

        bool isLegacyBitmapEngine = !string.IsNullOrWhiteSpace(detectedEngineName) &&
            (detectedEngineName.Contains("Frozenbyte", StringComparison.OrdinalIgnoreCase) ||
             detectedEngineName.Contains("Unreal Engine 3", StringComparison.OrdinalIgnoreCase));

        FontCompatibilityMode recommendedMode;
        if (hasMissingTurkish)
        {
            recommendedMode = FontCompatibilityMode.VectorMissingTurkish;
        }
        else if (hasReadableVectorFonts)
        {
            recommendedMode = FontCompatibilityMode.VectorTurkishReady;
        }
        else if (bitmapFontCount > 0 || isLegacyBitmapEngine)
        {
            recommendedMode = FontCompatibilityMode.BitmapLegacyAsciiRecommended;
        }
        else
        {
            recommendedMode = FontCompatibilityMode.Unknown;
        }

        string summary = BuildSummary(recommendedMode, vectorFonts, bitmapFontCount);
        return new GameFontAnalysis(recommendedMode, vectorFonts, bitmapFontCount, summary);
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return true;
        }
    }

    private static string BuildSummary(
        FontCompatibilityMode mode,
        IReadOnlyList<FontGlyphReport> vectorFonts,
        int bitmapFontCount)
    {
        int readableCount = vectorFonts.Count(f => f.IsReadable);
        int missingCount = vectorFonts.Count(f => f.IsReadable && !f.SupportsAllTurkishGlyphs);

        return mode switch
        {
            FontCompatibilityMode.VectorMissingTurkish =>
                $"{missingCount} of {readableCount} readable vector font(s) lack full Turkish glyph support.",
            FontCompatibilityMode.VectorTurkishReady =>
                $"All {readableCount} readable vector font(s) support Turkish characters.",
            FontCompatibilityMode.BitmapLegacyAsciiRecommended =>
                $"Legacy bitmap/ASCII font pipeline detected ({bitmapFontCount} bitmap font file(s)); ASCII fallback recommended.",
            _ => "No readable vector or legacy bitmap fonts detected."
        };
    }
}
