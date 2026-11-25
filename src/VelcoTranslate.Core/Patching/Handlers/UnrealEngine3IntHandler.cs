using System.Globalization;
using VelcoTranslate.Core.Diagnostics;
using VelcoTranslate.Core.Patching.Models;

namespace VelcoTranslate.Core.Patching.Handlers;

/// <summary>
/// Supports Unreal Engine 3 localization files under <c>Localization/INT/*.int</c>
/// (e.g. Outlast, BioShock, Batman Arkham, Borderlands, Mass Effect, Dishonored).
/// Preserves UTF-16LE/UTF-8 BOMs, line endings, and skips technical font/IME/editor sections.
/// </summary>
public sealed class UnrealEngine3IntHandler : IGamePatchHandler
{
    private static readonly HashSet<string> SkippedSections = new(StringComparer.OrdinalIgnoreCase)
    {
        "FontLib",
        "Fonts",
        "IME",
        "Public",
        "Errors",
        "General"
    };

    private static readonly string[] SkippedFileNameTokens =
    {
        "editor",
        "unrealed",
        "engine",
        "core",
        "launch",
        "startup",
        "gfxui"
    };

    public string EngineName => "Unreal Engine 3 (.int)";

    public int Priority => 75;

    public GameDetectionResult Detect(string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
        {
            return new GameDetectionResult(false, EngineName, "Directory not found.", 0, Array.Empty<string>());
        }

        string fullGameDir = Path.GetFullPath(gameDirectory);
        List<(string RelativePath, string FullPath)> candidates = EnumerateIntFiles(fullGameDir);

        int estimatedEntries = 0;
        var validFiles = new List<string>(candidates.Count);

        foreach ((string relPath, string fullPath) in candidates)
        {
            try
            {
                var extracted = new List<PatchEntry>();
                ExtractFromFile(fullPath, relPath, extracted);
                if (extracted.Count > 0)
                {
                    Log.Info("PATCHER", $"[UE3] Detected target='{relPath}' entries={extracted.Count}");
                    validFiles.Add(relPath);
                    estimatedEntries += extracted.Count;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn("PATCHER", $"[TRACE][UE3] Target='{relPath}' skipped due to {ex.GetType().Name}: {ex.Message}");
            }
        }

        if (validFiles.Count == 0)
        {
            return new GameDetectionResult(false, EngineName, "No Unreal Engine 3 .int localization files found.", 0, Array.Empty<string>());
        }

        return new GameDetectionResult(
            true,
            EngineName,
            $"Detected {validFiles.Count} Unreal Engine 3 (.int) localization file(s).",
            estimatedEntries,
            validFiles);
    }

    public IReadOnlyList<PatchEntry> Extract(string gameDirectory, IReadOnlyList<string>? explicitFiles = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);

        string fullGameDir = Path.GetFullPath(gameDirectory);
        bool isExplicit = explicitFiles is not null;
        List<(string RelativePath, string FullPath)> files = ResolveTargetFiles(fullGameDir, explicitFiles);
        var entries = new List<PatchEntry>();

        foreach ((string relPath, string fullPath) in files)
        {
            try
            {
                ExtractFromFile(fullPath, relPath, entries);
            }
            catch (Exception ex) when (!isExplicit && ex is IOException or UnauthorizedAccessException)
            {
                // Skip unreadable files during directory-wide scan.
            }
        }

        return entries;
    }

    public int Inject(
        string gameDirectory,
        IReadOnlyDictionary<string, string> translations,
        IReadOnlyList<string>? explicitFiles = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        ArgumentNullException.ThrowIfNull(translations);

        if (translations.Count == 0)
        {
            return 0;
        }

        string fullGameDir = Path.GetFullPath(gameDirectory);
        bool isExplicit = explicitFiles is not null;
        List<(string RelativePath, string FullPath)> files = ResolveTargetFiles(fullGameDir, explicitFiles);

        int totalUpdated = 0;
        foreach ((string relPath, string fullPath) in files)
        {
            try
            {
                DetectedFileText detected = EncodingHelper.ReadWithEncoding(fullPath);
                (int updated, string? modifiedContent) = InjectIntoContent(detected, relPath, translations);
                if (updated > 0 && modifiedContent is not null)
                {
                    byte[] encoded = EncodingHelper.EncodeBytes(modifiedContent, detected.Encoding);
                    PatchFileSystem.WriteBytesAtomically(fullPath, encoded);
                    totalUpdated += updated;
                }
            }
            catch (Exception ex) when (!isExplicit && ex is IOException or UnauthorizedAccessException)
            {
                // Skip unreadable files during directory-wide scan.
            }
        }

        return totalUpdated;
    }

    private static List<(string RelativePath, string FullPath)> ResolveTargetFiles(
        string fullGameDir,
        IReadOnlyList<string>? explicitFiles)
    {
        if (explicitFiles is null)
        {
            return EnumerateIntFiles(fullGameDir);
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<(string, string)>(explicitFiles.Count);

        foreach (string relativePath in explicitFiles)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                continue;
            }

            string fullPath = PatchFileSystem.ResolveSafePath(fullGameDir, relativePath);
            if (!File.Exists(fullPath))
            {
                continue;
            }

            if (!Path.GetExtension(fullPath).Equals(".int", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string canonicalRel = PatchFileSystem.NormalizeRelativePath(Path.GetRelativePath(fullGameDir, fullPath));
            if (seen.Add(canonicalRel))
            {
                result.Add((canonicalRel, fullPath));
            }
        }

        return result;
    }

    private static List<(string RelativePath, string FullPath)> EnumerateIntFiles(string fullGameDir)
    {
        var result = new List<(string RelativePath, string FullPath)>();
        if (!Directory.Exists(fullGameDir))
        {
            return result;
        }

        foreach (string fullPath in Directory.EnumerateFiles(fullGameDir, "*.int", SearchOption.AllDirectories))
        {
            string fileName = Path.GetFileName(fullPath);
            if (fileName.Equals(BackupManager.ManifestFileName, StringComparison.OrdinalIgnoreCase) ||
                fileName.EndsWith(BackupManager.BackupExtension, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string relPath = PatchFileSystem.NormalizeRelativePath(Path.GetRelativePath(fullGameDir, fullPath));
            if (!IsLocalizationIntPath(relPath) || IsSkippedFileName(fileName))
            {
                continue;
            }

            result.Add((relPath, fullPath));
        }

        result.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.RelativePath, b.RelativePath));
        return result;
    }

    private static bool IsLocalizationIntPath(string normalizedRelPath)
    {
        // Standard UE3 layout: <Game>Game/Localization/INT/*.int (exclude Engine/Localization/)
        if (normalizedRelPath.StartsWith("Engine/", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return normalizedRelPath.Contains("/Localization/INT/", StringComparison.OrdinalIgnoreCase) ||
               normalizedRelPath.StartsWith("Localization/INT/", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSkippedFileName(string fileName)
    {
        string stem = Path.GetFileNameWithoutExtension(fileName);
        foreach (string token in SkippedFileNameTokens)
        {
            if (stem.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static void ExtractFromFile(string fullPath, string relPath, List<PatchEntry> entries)
    {
        DetectedFileText detected = EncodingHelper.ReadWithEncoding(fullPath);
        string[] lines = PatchFileSystem.SplitLines(detected.Content);
        string currentSection = string.Empty;

        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].Trim();
            if (trimmed.StartsWith('[') && trimmed.EndsWith(']') && trimmed.Length >= 2)
            {
                currentSection = trimmed[1..^1].Trim();
                continue;
            }

            if (IsSkippedSection(currentSection))
            {
                continue;
            }

            if (!TryParseIntLine(lines[i], out ParsedIntLine parsed))
            {
                continue;
            }

            entries.Add(new PatchEntry($"{relPath}::line:{i}", parsed.Value, relPath));
        }
    }

    private static (int Updated, string? Content) InjectIntoContent(
        DetectedFileText detected,
        string relPath,
        IReadOnlyDictionary<string, string> translations)
    {
        string[] lines = PatchFileSystem.SplitLines(detected.Content);
        string currentSection = string.Empty;
        int updated = 0;

        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].Trim();
            if (trimmed.StartsWith('[') && trimmed.EndsWith(']') && trimmed.Length >= 2)
            {
                currentSection = trimmed[1..^1].Trim();
                continue;
            }

            if (IsSkippedSection(currentSection))
            {
                continue;
            }

            if (!TryParseIntLine(lines[i], out ParsedIntLine parsed))
            {
                continue;
            }

            string key = $"{relPath}::line:{i}";
            if (!translations.TryGetValue(key, out string? translated))
            {
                continue;
            }

            string sanitized = translated
                .Replace("\r\n", "\\n", StringComparison.Ordinal)
                .Replace("\r", "\\n", StringComparison.Ordinal)
                .Replace("\n", "\\n", StringComparison.Ordinal);

            lines[i] = parsed.IsQuoted
                ? parsed.Prefix + "\"" + sanitized.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"" + parsed.Suffix
                : parsed.Prefix + sanitized + parsed.Suffix;
            updated++;
        }

        if (updated == 0)
        {
            return (0, null);
        }

        return (updated, string.Join(detected.NewLine, lines));
    }

    private static bool IsSkippedSection(string section)
    {
        if (string.IsNullOrWhiteSpace(section))
        {
            return false;
        }

        return SkippedSections.Contains(section) ||
               section.StartsWith("Engine.", StringComparison.OrdinalIgnoreCase) ||
               section.StartsWith("Core.", StringComparison.OrdinalIgnoreCase) ||
               section.StartsWith("Editor.", StringComparison.OrdinalIgnoreCase) ||
               section.StartsWith("UnrealEd.", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryParseIntLine(string line, out ParsedIntLine parsed)
    {
        parsed = default;

        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        string trimmedStart = line.TrimStart();
        if (trimmedStart.StartsWith(';') ||
            trimmedStart.StartsWith('#') ||
            trimmedStart.StartsWith("//", StringComparison.Ordinal))
        {
            return false;
        }

        int eqIndex = line.IndexOf('=');
        if (eqIndex <= 0)
        {
            return false;
        }

        ReadOnlySpan<char> keySpan = line.AsSpan(0, eqIndex).Trim();
        if (keySpan.IsEmpty)
        {
            return false;
        }

        string prefix = line[..(eqIndex + 1)];
        string valueRegion = line[(eqIndex + 1)..];
        if (string.IsNullOrWhiteSpace(valueRegion))
        {
            return false;
        }

        string trimmedValue = valueRegion.Trim();
        if (trimmedValue.Length >= 2 && trimmedValue[0] == '"' && trimmedValue[^1] == '"')
        {
            string inner = trimmedValue[1..^1];
            if (!IsTranslatableValue(inner))
            {
                return false;
            }

            int openQuoteOffset = valueRegion.IndexOf('"');
            int closeQuoteOffset = valueRegion.LastIndexOf('"');
            parsed = new ParsedIntLine(
                prefix + valueRegion[..openQuoteOffset],
                inner,
                valueRegion[(closeQuoteOffset + 1)..],
                IsQuoted: true);
            return true;
        }

        if (!IsTranslatableValue(trimmedValue))
        {
            return false;
        }

        int leadingWs = 0;
        while (leadingWs < valueRegion.Length && char.IsWhiteSpace(valueRegion[leadingWs]))
        {
            leadingWs++;
        }

        int trailingStart = valueRegion.TrimEnd().Length;
        parsed = new ParsedIntLine(
            prefix + valueRegion[..leadingWs],
            valueRegion[leadingWs..trailingStart],
            valueRegion[trailingStart..],
            IsQuoted: false);
        return true;
    }

    private static bool IsTranslatableValue(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        if (decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
        {
            return false;
        }

        // Skip single-token asset/package references such as "OLFonts.fonts_en" or "Package/Path/Asset"
        if (!value.Contains(' ') &&
            (value.Contains('/') || value.Contains('\\') || IsDottedIdentifier(value)))
        {
            return false;
        }

        return value.Any(char.IsLetter);
    }

    private static bool IsDottedIdentifier(string value)
    {
        if (!value.Contains('.'))
        {
            return false;
        }

        // Allow normal sentences ending in a period (e.g., "Please.")
        if (value.EndsWith('.') && value.IndexOf('.') == value.Length - 1)
        {
            return false;
        }

        foreach (char c in value)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c == '_' || c == '.'))
            {
                return false;
            }
        }

        return true;
    }

    private readonly record struct ParsedIntLine(string Prefix, string Value, string Suffix, bool IsQuoted);
}
