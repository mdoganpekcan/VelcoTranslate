using System.Globalization;
using System.Text;
using VelcoTranslate.Core.Diagnostics;
using VelcoTranslate.Core.Patching.Models;

namespace VelcoTranslate.Core.Patching.Handlers;

public sealed class UnityAutoTranslatorHandler : IGamePatchHandler
{
    public const string MissingXUnitySummary =
        "Unity oyunu tespit edildi; statik çeviri için BepInEx + XUnity.AutoTranslator kurulu olmalı veya Canlı Altyazı modunu kullanın.";

    public string EngineName => "Unity (XUnity.AutoTranslator)";

    public int Priority => 80;

    public GameDetectionResult Detect(string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
        {
            return new GameDetectionResult(false, EngineName, "Directory not found.", 0, Array.Empty<string>());
        }

        string fullGameDir = Path.GetFullPath(gameDirectory);
        bool isUnityGame = IsUnityGameDirectory(fullGameDir);
        if (!isUnityGame)
        {
            return new GameDetectionResult(false, EngineName, "No Unity game structure detected.", 0, Array.Empty<string>());
        }

        List<TargetFile> candidates = EnumerateTranslationFiles(fullGameDir);
        int estimatedEntries = 0;
        var validFiles = new List<string>(candidates.Count);

        foreach (TargetFile target in candidates)
        {
            try
            {
                var extracted = new List<PatchEntry>();
                ExtractFromFile(target.FullPath, target.RelativePath, extracted);

                if (extracted.Count > 0)
                {
                    Log.Info("PATCHER", $"[UNITY] Detected target='{target.RelativePath}' entries={extracted.Count}");
                    validFiles.Add(target.RelativePath);
                    estimatedEntries += extracted.Count;
                }
            }
            catch (Exception ex) when (IsIoException(ex))
            {
                Log.Warn("PATCHER", $"[TRACE][UNITY] Target='{target.RelativePath}' skipped due to {ex.GetType().Name}: {ex.Message}");
            }
        }

        if (validFiles.Count == 0)
        {
            return new GameDetectionResult(false, EngineName, MissingXUnitySummary, 0, Array.Empty<string>());
        }

        return new GameDetectionResult(
            true,
            EngineName,
            $"Detected {validFiles.Count} XUnity.AutoTranslator translation file(s).",
            estimatedEntries,
            validFiles);
    }

    public IReadOnlyList<PatchEntry> Extract(string gameDirectory, IReadOnlyList<string>? explicitFiles = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);

        string fullGameDir = Path.GetFullPath(gameDirectory);
        bool isExplicit = explicitFiles is not null;
        List<TargetFile> targets = ResolveTargets(fullGameDir, explicitFiles);
        var entries = new List<PatchEntry>();

        foreach (TargetFile target in targets)
        {
            try
            {
                ExtractFromFile(target.FullPath, target.RelativePath, entries);
            }
            catch (Exception ex) when (!isExplicit && IsIoException(ex))
            {
                // Skip unreadable files during directory-wide scans.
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
        List<TargetFile> targets = ResolveTargets(fullGameDir, explicitFiles);

        int totalUpdated = 0;
        foreach (TargetFile target in targets)
        {
            try
            {
                totalUpdated += InjectFile(target.FullPath, target.RelativePath, translations);
            }
            catch (Exception ex) when (!isExplicit && IsIoException(ex))
            {
                // Skip unreadable files during directory-wide scans.
            }
        }

        return totalUpdated;
    }

    public static bool ConfigureAutoTranslatorIni(string gameDirectory, string targetLang = "tr", string sourceLang = "en")
    {
        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(targetLang) || string.IsNullOrWhiteSpace(sourceLang))
        {
            return false;
        }

        string fullGameDir = Path.GetFullPath(gameDirectory);
        string configDir = Path.Combine(fullGameDir, "BepInEx", "config");
        if (!Directory.Exists(configDir))
        {
            return false;
        }

        string iniPath = Path.Combine(configDir, "AutoTranslatorConfig.ini");
        string normalizedTarget = targetLang.Trim();
        string normalizedSource = sourceLang.Trim();

        if (!File.Exists(iniPath))
        {
            string freshIni =
                "[General]\r\n" +
                $"Language={normalizedTarget}\r\n" +
                $"FromLanguage={normalizedSource}\r\n";
            byte[] freshBytes = EncodingHelper.EncodeBytes(freshIni, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            PatchFileSystem.WriteBytesAtomically(iniPath, freshBytes);
            return true;
        }

        DetectedFileText detected = EncodingHelper.ReadWithEncoding(iniPath);
        string updatedContent = UpdateIniContent(detected, normalizedTarget, normalizedSource);
        byte[] encoded = EncodingHelper.EncodeBytes(updatedContent, detected.Encoding);
        PatchFileSystem.WriteBytesAtomically(iniPath, encoded);
        return true;
    }

    private static string UpdateIniContent(DetectedFileText detected, string targetLang, string sourceLang)
    {
        List<string> lines = PatchFileSystem.SplitLines(detected.Content).ToList();

        int generalSectionIndex = -1;
        int generalSectionEndIndex = lines.Count;
        bool insideGeneral = false;
        bool updatedLanguage = false;
        bool updatedFromLanguage = false;

        for (int i = 0; i < lines.Count; i++)
        {
            string trimmed = lines[i].Trim();
            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                if (insideGeneral)
                {
                    generalSectionEndIndex = i;
                    insideGeneral = false;
                }

                if (trimmed.Equals("[General]", StringComparison.OrdinalIgnoreCase))
                {
                    generalSectionIndex = i;
                    insideGeneral = true;
                }

                continue;
            }

            if (!insideGeneral || trimmed.Length == 0 || trimmed.StartsWith(';') || trimmed.StartsWith('#'))
            {
                continue;
            }

            int eq = lines[i].IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            string key = lines[i][..eq].Trim();
            if (key.Equals("Language", StringComparison.OrdinalIgnoreCase))
            {
                lines[i] = $"Language={targetLang}";
                updatedLanguage = true;
            }
            else if (key.Equals("FromLanguage", StringComparison.OrdinalIgnoreCase))
            {
                lines[i] = $"FromLanguage={sourceLang}";
                updatedFromLanguage = true;
            }
        }

        if (generalSectionIndex < 0)
        {
            if (lines.Count > 0 && !string.IsNullOrWhiteSpace(lines[^1]))
            {
                lines.Add(string.Empty);
            }

            lines.Add("[General]");
            lines.Add($"Language={targetLang}");
            lines.Add($"FromLanguage={sourceLang}");
        }
        else
        {
            int insertIndex = generalSectionEndIndex;
            while (insertIndex > generalSectionIndex + 1 && string.IsNullOrWhiteSpace(lines[insertIndex - 1]))
            {
                insertIndex--;
            }

            if (!updatedLanguage)
            {
                lines.Insert(insertIndex++, $"Language={targetLang}");
            }

            if (!updatedFromLanguage)
            {
                lines.Insert(insertIndex, $"FromLanguage={sourceLang}");
            }
        }

        return string.Join(detected.NewLine, lines);
    }

    private static bool IsUnityGameDirectory(string fullGameDir)
    {
        bool hasUnityPlayer = File.Exists(Path.Combine(fullGameDir, "UnityPlayer.dll"));
        bool hasGameAssembly = File.Exists(Path.Combine(fullGameDir, "GameAssembly.dll"));

        foreach (string dir in Directory.EnumerateDirectories(fullGameDir, "*_Data", SearchOption.TopDirectoryOnly))
        {
            if (hasUnityPlayer || hasGameAssembly || Directory.Exists(Path.Combine(dir, "Managed")))
            {
                return true;
            }
        }

        return false;
    }

    private static List<TargetFile> ResolveTargets(string fullGameDir, IReadOnlyList<string>? explicitFiles)
    {
        if (explicitFiles is null)
        {
            return EnumerateTranslationFiles(fullGameDir);
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<TargetFile>(explicitFiles.Count);

        foreach (string relativePath in explicitFiles)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                continue;
            }

            string fullPath = PatchFileSystem.ResolveSafePath(fullGameDir, relativePath);
            if (!File.Exists(fullPath) || IsIgnoredFileName(Path.GetFileName(fullPath)))
            {
                continue;
            }

            if (!Path.GetExtension(fullPath).Equals(".txt", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string canonicalRel = PatchFileSystem.NormalizeRelativePath(Path.GetRelativePath(fullGameDir, fullPath));
            if (seen.Add(canonicalRel))
            {
                result.Add(new TargetFile(canonicalRel, fullPath));
            }
        }

        return result;
    }

    private static List<TargetFile> EnumerateTranslationFiles(string fullGameDir)
    {
        var result = new List<TargetFile>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string[] translationRoots =
        {
            Path.Combine(fullGameDir, "BepInEx", "Translation"),
            Path.Combine(fullGameDir, "Translation")
        };

        foreach (string root in translationRoots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (string fullPath in Directory.EnumerateFiles(root, "*.txt", SearchOption.AllDirectories))
            {
                if (IsIgnoredFileName(Path.GetFileName(fullPath)))
                {
                    continue;
                }

                string relPath = PatchFileSystem.NormalizeRelativePath(Path.GetRelativePath(fullGameDir, fullPath));
                if (!IsInTextSubdirectory(relPath))
                {
                    continue;
                }

                if (seen.Add(relPath))
                {
                    result.Add(new TargetFile(relPath, fullPath));
                }
            }
        }

        result.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.RelativePath, b.RelativePath));
        return result;
    }

    private static bool IsInTextSubdirectory(string normalizedRelPath)
    {
        string[] segments = normalizedRelPath.Split('/');
        // Expected: BepInEx/Translation/.../Text/<file>.txt or Translation/.../Text/<file>.txt
        return segments.Length >= 4 &&
               segments[^2].Equals("Text", StringComparison.OrdinalIgnoreCase);
    }

    private static void ExtractFromFile(string fullPath, string relPath, List<PatchEntry> entries)
    {
        DetectedFileText detected = EncodingHelper.ReadWithEncoding(fullPath);
        string[] lines = PatchFileSystem.SplitLines(detected.Content);

        for (int i = 0; i < lines.Length; i++)
        {
            if (!TryParseXUnityLine(lines[i], out ParsedXUnityLine parsed))
            {
                continue;
            }

            if (!NeedsTranslation(parsed.Source, parsed.Translation))
            {
                continue;
            }

            entries.Add(new PatchEntry($"{relPath}::line:{i}", parsed.Source, relPath));
        }
    }

    private static int InjectFile(
        string fullPath,
        string relPath,
        IReadOnlyDictionary<string, string> translations)
    {
        DetectedFileText detected = EncodingHelper.ReadWithEncoding(fullPath);
        string[] lines = PatchFileSystem.SplitLines(detected.Content);
        int updated = 0;

        for (int i = 0; i < lines.Length; i++)
        {
            if (!TryParseXUnityLine(lines[i], out ParsedXUnityLine parsed))
            {
                continue;
            }

            string key = $"{relPath}::line:{i}";
            if (!translations.TryGetValue(key, out string? translated) || string.IsNullOrEmpty(translated))
            {
                continue;
            }

            string newLine = parsed.RawSource + "=" + EscapeXUnityValue(translated);
            if (!string.Equals(newLine, lines[i], StringComparison.Ordinal))
            {
                lines[i] = newLine;
                updated++;
            }
        }

        if (updated == 0)
        {
            return 0;
        }

        string modifiedContent = string.Join(detected.NewLine, lines);
        byte[] encoded = EncodingHelper.EncodeBytes(modifiedContent, detected.Encoding);
        PatchFileSystem.WriteBytesAtomically(fullPath, encoded);
        return updated;
    }

    private static bool TryParseXUnityLine(string line, out ParsedXUnityLine parsed)
    {
        parsed = default;

        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        string trimmedStart = line.TrimStart();
        if (trimmedStart.StartsWith("//", StringComparison.Ordinal) ||
            trimmedStart.StartsWith('#') ||
            trimmedStart.StartsWith("r:", StringComparison.Ordinal) ||
            trimmedStart.StartsWith("sr:", StringComparison.Ordinal))
        {
            return false;
        }

        int sepIndex = FindUnescapedEquals(line);
        if (sepIndex <= 0)
        {
            return false;
        }

        string rawSource = line[..sepIndex];
        string rawTranslation = line[(sepIndex + 1)..];

        string unescapedSource = UnescapeXUnityValue(rawSource);
        if (string.IsNullOrWhiteSpace(unescapedSource) || IsNumericOnly(unescapedSource))
        {
            return false;
        }

        string unescapedTranslation = UnescapeXUnityValue(rawTranslation);
        parsed = new ParsedXUnityLine(rawSource, unescapedSource, unescapedTranslation);
        return true;
    }

    private static bool NeedsTranslation(string source, string translation) =>
        string.IsNullOrWhiteSpace(translation) ||
        string.Equals(source, translation, StringComparison.Ordinal);

    private static int FindUnescapedEquals(string line)
    {
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '\\' && i + 1 < line.Length)
            {
                i++;
                continue;
            }

            if (c == '=')
            {
                return i;
            }
        }

        return -1;
    }

    private static string UnescapeXUnityValue(string raw)
    {
        if (!raw.Contains('\\'))
        {
            return raw;
        }

        var sb = new StringBuilder(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '\\' && i + 1 < raw.Length)
            {
                char next = raw[i + 1];
                switch (next)
                {
                    case '=':
                        sb.Append('=');
                        i++;
                        continue;
                    case 'n':
                        sb.Append('\n');
                        i++;
                        continue;
                    case 'r':
                        sb.Append('\r');
                        i++;
                        continue;
                    case '\\':
                        sb.Append('\\');
                        i++;
                        continue;
                }
            }

            sb.Append(raw[i]);
        }

        return sb.ToString();
    }

    private static string EscapeXUnityValue(string value)
    {
        var sb = new StringBuilder(value.Length + 8);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '\\')
            {
                sb.Append("\\\\");
            }
            else if (c == '=')
            {
                sb.Append("\\=");
            }
            else if (c == '\r')
            {
                if (i + 1 < value.Length && value[i + 1] == '\n')
                {
                    i++;
                }

                sb.Append("\\n");
            }
            else if (c == '\n')
            {
                sb.Append("\\n");
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    private static bool IsNumericOnly(string value) =>
        decimal.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out _);

    private static bool IsIgnoredFileName(string fileName) =>
        fileName.Equals(BackupManager.ManifestFileName, StringComparison.OrdinalIgnoreCase) ||
        fileName.EndsWith(BackupManager.BackupExtension, StringComparison.OrdinalIgnoreCase);

    private static bool IsIoException(Exception ex) =>
        ex is IOException or UnauthorizedAccessException;

    private readonly record struct TargetFile(string RelativePath, string FullPath);

    private readonly record struct ParsedXUnityLine(string RawSource, string Source, string Translation);
}
