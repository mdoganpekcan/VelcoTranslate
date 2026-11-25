using System.Text.Json;
using System.Xml;
using VelcoTranslate.Core.Patching.Handlers.Formats;
using VelcoTranslate.Core.Patching.Models;

namespace VelcoTranslate.Core.Patching.Handlers;

public sealed class GenericTextHandler : IGamePatchHandler
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".json",
        ".txt",
        ".csv",
        ".po",
        ".xml"
    };

    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git",
        "config",
        "profiles",
        "saves",
        "saved",
        "logs",
        "cache",
        "binaries",
        "mods",
        "version",
        "legal",
        "licenses",
        "licences",
        "plugins",
        "engine",
        "webview2"
    };

    private static readonly string[] SkippedDirectorySubstrings =
    {
        "webview2",
        "crashreport"
    };

    private static readonly string[] SkippedFileNameSubstrings =
    {
        "readme",
        "license",
        "licence",
        "changelog",
        "credits",
        "keybind",
        "defaultbind",
        "options",
        "settings",
        "config",
        "steam_appid",
        "current_profile",
        "eula",
        "thirdpartynotices",
        "privacypolicy",
        "privacy_policy",
        "termsofservice",
        "terms_of_service"
    };

    private static readonly HashSet<string> SkippedFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "changes.txt",
        "launcher.txt",
        "main.txt",
        "steam.txt",
        "steam_en.txt",
        "version_branch.txt",
        "runtimeinitializeonloads.json",
        "scriptingassemblies.json",
        "catalog.json"
    };

    private static readonly HashSet<string> LocalizationTokenIndicators = new(StringComparer.OrdinalIgnoreCase)
    {
        "locale",
        "locales",
        "localization",
        "localisation",
        "lang",
        "langs",
        "language",
        "languages",
        "i18n",
        "l10n",
        "subtitle",
        "subtitles",
        "dialogue",
        "dialogues",
        "dialog",
        "dialogs",
        "strings",
        "stringtable",
        "text",
        "texts"
    };

    private static readonly string[] LocalizationSubstringIndicators =
    {
        "localization",
        "localisation",
        "subtitle",
        "dialogue",
        "language",
        "i18n",
        "l10n"
    };

    private static readonly HashSet<string> LanguageFileStems = new(StringComparer.OrdinalIgnoreCase)
    {
        "en", "en-us", "en_us", "en-gb", "en_gb", "english",
        "tr", "tr-tr", "tr_tr", "turkish",
        "fr", "de", "es", "it", "pt", "pt-br", "pt_br",
        "ru", "ja", "ko", "zh", "zh-cn", "zh_cn", "zh-tw", "zh_tw", "pl"
    };

    private static readonly char[] TokenSeparators = { '/', '\\', '_', '-', '.', ' ' };

    public string EngineName => "Generic Text";

    public int Priority => 10;

    public GameDetectionResult Detect(string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
        {
            return new GameDetectionResult(false, EngineName, "Directory not found.", 0, Array.Empty<string>());
        }

        string fullGameDir = Path.GetFullPath(gameDirectory);
        List<(string RelativePath, string FullPath)> candidateFiles = EnumerateSupportedFiles(fullGameDir);

        int estimatedEntries = 0;
        var validFiles = new List<string>(candidateFiles.Count);

        foreach ((string relPath, string fullPath) in candidateFiles)
        {
            try
            {
                var extracted = new List<PatchEntry>();
                ExtractFile(fullPath, relPath, extracted);
                if (extracted.Count > 0)
                {
                    validFiles.Add(relPath);
                    estimatedEntries += extracted.Count;
                }
            }
            catch (Exception ex) when (IsParseOrIoException(ex))
            {
                // Skip unreadable or malformed files during directory-wide detection.
            }
        }

        if (validFiles.Count == 0)
        {
            return new GameDetectionResult(false, EngineName, "No supported text files found.", 0, Array.Empty<string>());
        }

        return new GameDetectionResult(
            true,
            EngineName,
            $"Detected {validFiles.Count} generic text file(s).",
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
                ExtractFile(fullPath, relPath, entries);
            }
            catch (Exception ex) when (!isExplicit && IsParseOrIoException(ex))
            {
                // Skip malformed/unreadable files during directory-wide scans.
            }
            catch (Exception ex) when (isExplicit && IsParseException(ex))
            {
                throw new InvalidDataException($"Failed to parse '{relPath}': {ex.Message}", ex);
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

        string fullGameDir = Path.GetFullPath(gameDirectory);
        bool isExplicit = explicitFiles is not null;
        List<(string RelativePath, string FullPath)> files = ResolveTargetFiles(fullGameDir, explicitFiles);

        int totalUpdated = 0;
        foreach ((string relPath, string fullPath) in files)
        {
            try
            {
                totalUpdated += InjectFile(fullPath, relPath, translations);
            }
            catch (Exception ex) when (!isExplicit && IsParseOrIoException(ex))
            {
                // Skip malformed/unreadable files during directory-wide scans.
            }
            catch (Exception ex) when (isExplicit && IsParseException(ex))
            {
                throw new InvalidDataException($"Failed to parse '{relPath}': {ex.Message}", ex);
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
            return EnumerateSupportedFiles(fullGameDir);
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<(string RelativePath, string FullPath)>(explicitFiles.Count);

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

            string canonicalRel = PatchFileSystem.NormalizeRelativePath(Path.GetRelativePath(fullGameDir, fullPath));
            if (seen.Add(canonicalRel))
            {
                result.Add((canonicalRel, fullPath));
            }
        }

        return result;
    }

    private static List<(string RelativePath, string FullPath)> EnumerateSupportedFiles(string fullGameDir)
    {
        var result = new List<(string RelativePath, string FullPath)>();
        if (!Directory.Exists(fullGameDir))
        {
            return result;
        }

        foreach (string fullPath in Directory.EnumerateFiles(fullGameDir, "*.*", SearchOption.AllDirectories))
        {
            string ext = Path.GetExtension(fullPath);
            if (!SupportedExtensions.Contains(ext))
            {
                continue;
            }

            string fileName = Path.GetFileName(fullPath);
            if (fileName.Equals(BackupManager.ManifestFileName, StringComparison.OrdinalIgnoreCase) ||
                fileName.EndsWith(BackupManager.BackupExtension, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string relPath = PatchFileSystem.NormalizeRelativePath(Path.GetRelativePath(fullGameDir, fullPath));
            if (IsExcludedAutoScanPath(relPath, fileName) || !IsLikelyLocalizationFile(relPath, fileName, ext))
            {
                continue;
            }

            result.Add((relPath, fullPath));
        }

        result.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.RelativePath, b.RelativePath));
        return result;
    }

    private static void ExtractFile(string fullPath, string relPath, List<PatchEntry> entries)
    {
        string ext = Path.GetExtension(fullPath).ToLowerInvariant();
        if (!SupportedExtensions.Contains(ext))
        {
            return;
        }

        DetectedFileText detected = EncodingHelper.ReadWithEncoding(fullPath);

        switch (ext)
        {
            case ".json":
                JsonTextCodec.Extract(detected.Content, relPath, entries);
                break;
            case ".txt":
                KeyValueTextCodec.Extract(detected.Content, relPath, entries);
                break;
            case ".csv":
                CsvTextCodec.Extract(detected.Content, relPath, entries);
                break;
            case ".po":
                PoTextCodec.Extract(detected.Content, relPath, entries);
                break;
            case ".xml":
                XmlTextCodec.Extract(detected.Content, relPath, entries);
                break;
        }
    }

    private static int InjectFile(
        string fullPath,
        string relPath,
        IReadOnlyDictionary<string, string> translations)
    {
        string ext = Path.GetExtension(fullPath).ToLowerInvariant();
        if (!SupportedExtensions.Contains(ext))
        {
            return 0;
        }

        DetectedFileText detected = EncodingHelper.ReadWithEncoding(fullPath);
        (int updated, string? modifiedContent) = ext switch
        {
            ".json" => JsonTextCodec.Inject(detected, relPath, translations),
            ".txt" => KeyValueTextCodec.Inject(detected, relPath, translations),
            ".csv" => CsvTextCodec.Inject(detected, relPath, translations),
            ".po" => PoTextCodec.Inject(detected, relPath, translations),
            ".xml" => XmlTextCodec.Inject(detected, relPath, translations),
            _ => (0, null)
        };

        if (updated > 0 && modifiedContent is not null)
        {
            byte[] encoded = EncodingHelper.EncodeBytes(modifiedContent, detected.Encoding);
            PatchFileSystem.WriteBytesAtomically(fullPath, encoded);
        }

        return updated;
    }

    private static bool IsExcludedAutoScanPath(string normalizedRelPath, string fileName)
    {
        if (IsSkippedAutoScanFileName(fileName) || IsInSkippedDirectory(normalizedRelPath))
        {
            return true;
        }

        // Exclude Unreal build manifests (e.g. Manifest_UFSFiles_Win64.txt, Manifest_NonUFSFiles_Win64.txt).
        if (fileName.StartsWith("manifest_", StringComparison.OrdinalIgnoreCase) &&
            fileName.EndsWith("_win64.txt", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Exclude Unity Addressables catalog paths (*_Data/StreamingAssets/aa/catalog.json).
        if (normalizedRelPath.Contains("_data/streamingassets/aa/", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static bool IsLikelyLocalizationFile(string normalizedRelPath, string fileName, string ext)
    {
        if (ext.Equals(".po", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string fileStem = Path.GetFileNameWithoutExtension(fileName);
        if (LanguageFileStems.Contains(fileStem))
        {
            return true;
        }

        // Inspect directory segments and filename stem without extension.
        string pathWithoutExt = normalizedRelPath.EndsWith(ext, StringComparison.OrdinalIgnoreCase)
            ? normalizedRelPath[..^ext.Length]
            : normalizedRelPath;

        foreach (string token in pathWithoutExt.Split(TokenSeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            if (LocalizationTokenIndicators.Contains(token))
            {
                return true;
            }

            foreach (string substringIndicator in LocalizationSubstringIndicators)
            {
                if (token.Contains(substringIndicator, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsSkippedAutoScanFileName(string fileName)
    {
        if (SkippedFileNames.Contains(fileName))
        {
            return true;
        }

        foreach (string token in SkippedFileNameSubstrings)
        {
            if (fileName.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsInSkippedDirectory(string normalizedRelPath)
    {
        int slash = normalizedRelPath.LastIndexOf('/');
        if (slash <= 0)
        {
            return false;
        }

        string dirPart = normalizedRelPath[..slash];
        foreach (string segment in dirPart.Split('/'))
        {
            if (SkippedDirectories.Contains(segment))
            {
                return true;
            }

            foreach (string sub in SkippedDirectorySubstrings)
            {
                if (segment.Contains(sub, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsParseException(Exception ex) =>
        ex is JsonException or XmlException or FormatException or InvalidDataException or ArgumentException;

    private static bool IsParseOrIoException(Exception ex) =>
        IsParseException(ex) || ex is IOException or UnauthorizedAccessException;
}
