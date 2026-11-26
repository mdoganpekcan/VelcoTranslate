namespace VelcoTranslate.Core.Patching.Fonts;

/// <summary>
/// Safely backs up and replaces game vector fonts that lack Turkish glyphs
/// with verified Turkish-compatible system or custom fonts.
/// </summary>
public sealed class GameFontPatcher
{
    private readonly BackupManager _backupManager;
    private readonly Func<FontStyleCategory, string?> _systemFontResolver;

    public GameFontPatcher(
        BackupManager? backupManager = null,
        Func<FontStyleCategory, string?>? systemFontResolver = null)
    {
        _backupManager = backupManager ?? new BackupManager();
        _systemFontResolver = systemFontResolver ?? ResolveDefaultSystemFont;
    }

    public FontPatchResult PatchMissingTurkishFonts(
        string gameDirectory,
        IReadOnlyList<FontGlyphReport> vectorFonts)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        ArgumentNullException.ThrowIfNull(vectorFonts);

        string fullGameDir = Path.GetFullPath(gameDirectory);
        var targets = vectorFonts
            .Where(f => f.IsReadable && !f.SupportsAllTurkishGlyphs)
            .ToList();

        if (targets.Count == 0)
        {
            return new FontPatchResult(0, 0, Array.Empty<string>(), "No fonts need patching.");
        }

        var validatedReplacements = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase);
        var patchPlan = new List<(string NormalizedRelativePath, string FullTargetPath, byte[] ReplacementBytes)>();
        int skippedCount = 0;

        foreach (FontGlyphReport target in targets)
        {
            string? replacementPath = _systemFontResolver(target.StyleCategory);
            if (string.IsNullOrWhiteSpace(replacementPath) || !File.Exists(replacementPath))
            {
                skippedCount++;
                continue;
            }

            if (!validatedReplacements.TryGetValue(replacementPath, out byte[]? replacementBytes))
            {
                FontGlyphReport replacementReport = TrueTypeGlyphInspector.InspectFile(
                    replacementPath,
                    Path.GetFileName(replacementPath));

                if (replacementReport.IsReadable && replacementReport.SupportsAllTurkishGlyphs)
                {
                    replacementBytes = File.ReadAllBytes(replacementPath);
                }
                else
                {
                    replacementBytes = null;
                }

                validatedReplacements[replacementPath] = replacementBytes;
            }

            if (replacementBytes is null)
            {
                skippedCount++;
                continue;
            }

            string fullTargetPath = PatchFileSystem.ResolveSafePath(fullGameDir, target.RelativePath);
            if (!File.Exists(fullTargetPath))
            {
                skippedCount++;
                continue;
            }

            string normalizedRelativePath = PatchFileSystem.NormalizeRelativePath(
                Path.GetRelativePath(fullGameDir, fullTargetPath));

            patchPlan.Add((normalizedRelativePath, fullTargetPath, replacementBytes));
        }

        if (patchPlan.Count == 0)
        {
            return new FontPatchResult(
                0,
                skippedCount,
                Array.Empty<string>(),
                "No valid Turkish replacement fonts were available.");
        }

        // Back up all target font files before modifying anything on disk.
        _backupManager.BackupFiles(fullGameDir, patchPlan.Select(p => p.NormalizedRelativePath));

        var patchedFiles = new List<string>(patchPlan.Count);
        foreach (var (normalizedRelativePath, fullTargetPath, replacementBytes) in patchPlan)
        {
            PatchFileSystem.WriteBytesAtomically(fullTargetPath, replacementBytes);
            patchedFiles.Add(normalizedRelativePath);
        }

        return new FontPatchResult(
            patchedFiles.Count,
            skippedCount,
            patchedFiles,
            $"Patched {patchedFiles.Count} font(s) with Turkish glyph support (skipped {skippedCount}).");
    }

    private static string? ResolveDefaultSystemFont(FontStyleCategory styleCategory)
    {
        string fontsDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        if (string.IsNullOrWhiteSpace(fontsDir) || !Directory.Exists(fontsDir))
        {
            return null;
        }

        string[] candidates = styleCategory switch
        {
            FontStyleCategory.BoldSans => ["segoeuib.ttf", "arialbd.ttf", "tahomabd.ttf"],
            FontStyleCategory.Serif => ["georgia.ttf", "times.ttf", "palatino.ttf"],
            FontStyleCategory.Monospace => ["consola.ttf", "cour.ttf", "lucon.ttf"],
            _ => ["segoeui.ttf", "arial.ttf", "tahoma.ttf"]
        };

        foreach (string candidate in candidates)
        {
            string fullPath = Path.Combine(fontsDir, candidate);
            if (File.Exists(fullPath))
            {
                return fullPath;
            }
        }

        return null;
    }
}
