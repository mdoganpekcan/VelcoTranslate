using System.Globalization;
using System.IO.Compression;
using System.Text;
using VelcoTranslate.Core.Diagnostics;
using VelcoTranslate.Core.Patching.Models;

namespace VelcoTranslate.Core.Patching.Handlers;

public sealed class FrozenbyteHandler : IGamePatchHandler
{
    private static readonly string[] LocalePathPrefixes =
    {
        "data/locales/en/",
        "data/locale/en/"
    };

    public string EngineName => "Frozenbyte (Shadowgrounds)";

    public int Priority => 100;

    public GameDetectionResult Detect(string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
        {
            return new GameDetectionResult(false, EngineName, "Directory not found.", 0, Array.Empty<string>());
        }

        string fullGameDir = Path.GetFullPath(gameDirectory);
        List<TargetFile> candidates = EnumerateAllTargets(fullGameDir);

        int estimatedEntries = 0;
        var validFiles = new List<string>(candidates.Count);

        foreach (TargetFile target in candidates)
        {
            try
            {
                var extracted = new List<PatchEntry>();
                if (target.IsArchive)
                {
                    ExtractFromArchive(target.FullPath, target.RelativePath, extracted);
                }
                else
                {
                    ExtractFromLooseFile(target.FullPath, target.RelativePath, extracted);
                }

                if (extracted.Count > 0)
                {
                    Log.Info("PATCHER", $"[FROZENBYTE] Detected target='{target.RelativePath}' isArchive={target.IsArchive} entries={extracted.Count}");
                    validFiles.Add(target.RelativePath);
                    estimatedEntries += extracted.Count;
                }
            }
            catch (Exception ex) when (IsArchiveOrIoException(ex))
            {
                Log.Warn("PATCHER", $"[TRACE][FROZENBYTE] Target='{target.RelativePath}' skipped due to {ex.GetType().Name}: {ex.Message}");
            }
        }

        if (validFiles.Count == 0)
        {
            return new GameDetectionResult(false, EngineName, "No Frozenbyte locale archives or files found.", 0, Array.Empty<string>());
        }

        return new GameDetectionResult(
            true,
            EngineName,
            $"Detected {validFiles.Count} Frozenbyte locale target(s).",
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
                if (target.IsArchive)
                {
                    ExtractFromArchive(target.FullPath, target.RelativePath, entries);
                }
                else
                {
                    ExtractFromLooseFile(target.FullPath, target.RelativePath, entries);
                }
            }
            catch (Exception ex) when (!isExplicit && IsArchiveOrIoException(ex))
            {
                // Skip malformed archives or unreadable files during directory-wide scans.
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
                if (target.IsArchive)
                {
                    totalUpdated += InjectArchive(target.FullPath, target.RelativePath, translations);
                }
                else
                {
                    totalUpdated += InjectLooseFile(target.FullPath, target.RelativePath, translations);
                }
            }
            catch (Exception ex) when (!isExplicit && IsArchiveOrIoException(ex))
            {
                // Skip malformed archives or unreadable files during directory-wide scans.
            }
        }

        return totalUpdated;
    }

    private static List<TargetFile> ResolveTargets(string fullGameDir, IReadOnlyList<string>? explicitFiles)
    {
        if (explicitFiles is null)
        {
            return EnumerateAllTargets(fullGameDir);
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

            string ext = Path.GetExtension(fullPath);
            bool isArchive = ext.Equals(".fbz", StringComparison.OrdinalIgnoreCase);
            bool isText = ext.Equals(".txt", StringComparison.OrdinalIgnoreCase);
            if (!isArchive && !isText)
            {
                continue;
            }

            string canonicalRel = PatchFileSystem.NormalizeRelativePath(Path.GetRelativePath(fullGameDir, fullPath));
            if (seen.Add(canonicalRel))
            {
                result.Add(new TargetFile(canonicalRel, fullPath, isArchive));
            }
        }

        return result;
    }

    private static List<TargetFile> EnumerateAllTargets(string fullGameDir)
    {
        var result = new List<TargetFile>();
        if (!Directory.Exists(fullGameDir))
        {
            return result;
        }

        foreach (string fullPath in Directory.EnumerateFiles(fullGameDir, "*.fbz", SearchOption.AllDirectories))
        {
            if (IsIgnoredFileName(Path.GetFileName(fullPath)))
            {
                continue;
            }

            string relPath = PatchFileSystem.NormalizeRelativePath(Path.GetRelativePath(fullGameDir, fullPath));
            if (relPath.StartsWith(".git/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            result.Add(new TargetFile(relPath, fullPath, IsArchive: true));
        }

        foreach (string subDir in new[] { Path.Combine("data", "locales", "en"), Path.Combine("data", "locale", "en") })
        {
            string looseLocaleDir = Path.Combine(fullGameDir, subDir);
            if (!Directory.Exists(looseLocaleDir))
            {
                continue;
            }

            foreach (string fullPath in Directory.EnumerateFiles(looseLocaleDir, "*.txt", SearchOption.AllDirectories))
            {
                if (IsIgnoredFileName(Path.GetFileName(fullPath)))
                {
                    continue;
                }

                string relPath = PatchFileSystem.NormalizeRelativePath(Path.GetRelativePath(fullGameDir, fullPath));
                result.Add(new TargetFile(relPath, fullPath, IsArchive: false));
            }
        }

        result.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.RelativePath, b.RelativePath));
        return result;
    }

    private static void ExtractFromArchive(string fbzFullPath, string archiveRelPath, List<PatchEntry> entries)
    {
        using var zip = ZipFile.OpenRead(fbzFullPath);

        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            string normalizedEntryPath = PatchFileSystem.NormalizeRelativePath(entry.FullName);
            if (!IsLocaleEntryPath(normalizedEntryPath))
            {
                continue;
            }

            byte[] rawBytes = ReadZipEntryBytes(entry);
            DetectedFileText detected = EncodingHelper.DecodeBytes(rawBytes);
            string keyPrefix = $"{archiveRelPath}::{normalizedEntryPath}";
            ExtractLines(detected.Content, keyPrefix, archiveRelPath, entries);
        }
    }

    private static void ExtractFromLooseFile(string fullPath, string relPath, List<PatchEntry> entries)
    {
        DetectedFileText detected = EncodingHelper.ReadWithEncoding(fullPath);
        ExtractLines(detected.Content, relPath, relPath, entries);
    }

    private static int InjectArchive(
        string fbzFullPath,
        string archiveRelPath,
        IReadOnlyDictionary<string, string> translations)
    {
        var updatedEntryBytes = new Dictionary<int, byte[]>();
        int archiveUpdated = 0;

        using (var sourceZip = ZipFile.OpenRead(fbzFullPath))
        {
            for (int i = 0; i < sourceZip.Entries.Count; i++)
            {
                ZipArchiveEntry entry = sourceZip.Entries[i];
                string normalizedEntryPath = PatchFileSystem.NormalizeRelativePath(entry.FullName);
                if (!IsLocaleEntryPath(normalizedEntryPath))
                {
                    continue;
                }

                byte[] rawBytes = ReadZipEntryBytes(entry);
                DetectedFileText detected = EncodingHelper.DecodeBytes(rawBytes);
                string keyPrefix = $"{archiveRelPath}::{normalizedEntryPath}";

                (int updated, string? modifiedContent) = InjectLines(detected, keyPrefix, translations);
                if (updated > 0 && modifiedContent is not null)
                {
                    updatedEntryBytes[i] = EncodingHelper.EncodeBytes(modifiedContent, detected.Encoding);
                    archiveUpdated += updated;
                }
            }
        }

        if (archiveUpdated == 0)
        {
            return 0;
        }

        RebuildArchiveAtomically(fbzFullPath, updatedEntryBytes);
        return archiveUpdated;
    }

    private static void RebuildArchiveAtomically(string fbzFullPath, Dictionary<int, byte[]> updatedEntryBytes)
    {
        string tempPath = fbzFullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";

        try
        {
            using (var sourceZip = ZipFile.OpenRead(fbzFullPath))
            using (var destZip = ZipFile.Open(tempPath, ZipArchiveMode.Create))
            {
                for (int i = 0; i < sourceZip.Entries.Count; i++)
                {
                    ZipArchiveEntry srcEntry = sourceZip.Entries[i];

                    if (srcEntry.FullName.EndsWith('/') || srcEntry.FullName.EndsWith('\\'))
                    {
                        ZipArchiveEntry dirEntry = destZip.CreateEntry(srcEntry.FullName);
                        dirEntry.LastWriteTime = srcEntry.LastWriteTime;
                        dirEntry.ExternalAttributes = srcEntry.ExternalAttributes;
                        continue;
                    }

                    CompressionLevel compressionLevel = DetectCompressionLevel(srcEntry);
                    ZipArchiveEntry destEntry = destZip.CreateEntry(srcEntry.FullName, compressionLevel);
                    destEntry.LastWriteTime = srcEntry.LastWriteTime;
                    destEntry.ExternalAttributes = srcEntry.ExternalAttributes;

                    if (updatedEntryBytes.TryGetValue(i, out byte[]? modifiedBytes))
                    {
                        using Stream destStream = destEntry.Open();
                        destStream.Write(modifiedBytes, 0, modifiedBytes.Length);
                    }
                    else
                    {
                        using Stream srcStream = srcEntry.Open();
                        using Stream destStream = destEntry.Open();
                        srcStream.CopyTo(destStream);
                    }
                }
            }

            File.Move(tempPath, fbzFullPath, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* best-effort cleanup */ }
            }

            throw;
        }
    }

    private static int InjectLooseFile(
        string fullPath,
        string relPath,
        IReadOnlyDictionary<string, string> translations)
    {
        DetectedFileText detected = EncodingHelper.ReadWithEncoding(fullPath);
        (int updated, string? modifiedContent) = InjectLines(detected, relPath, translations);

        if (updated > 0 && modifiedContent is not null)
        {
            byte[] encoded = EncodingHelper.EncodeBytes(modifiedContent, detected.Encoding);
            PatchFileSystem.WriteBytesAtomically(fullPath, encoded);
        }

        return updated;
    }

    private static void ExtractLines(string content, string keyPrefix, string relativeFilePath, List<PatchEntry> entries)
    {
        string[] lines = PatchFileSystem.SplitLines(content);
        int braceDepth = 0;

        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].Trim();
            if (trimmed == "{")
            {
                braceDepth++;
                continue;
            }

            if (trimmed == "}")
            {
                if (braceDepth > 0) braceDepth--;
                continue;
            }

            if (braceDepth > 0)
            {
                if (!string.IsNullOrWhiteSpace(trimmed) && !trimmed.StartsWith("//", StringComparison.Ordinal))
                {
                    IReadOnlyList<RichTextSegment> segments = RichTextSegmentHelper.ExtractSegments(lines[i]);
                    foreach (RichTextSegment seg in segments)
                    {
                        entries.Add(new PatchEntry($"{keyPrefix}::line:{i}::seg:{seg.Index}", seg.Text, relativeFilePath));
                    }
                }

                continue;
            }

            if (!TryParseLocaleLine(lines[i], out ParsedLocaleLine parsed))
            {
                continue;
            }

            entries.Add(new PatchEntry($"{keyPrefix}::line:{i}", parsed.Value, relativeFilePath));
        }
    }

    private static (int Updated, string? Content) InjectLines(
        DetectedFileText detected,
        string keyPrefix,
        IReadOnlyDictionary<string, string> translations)
    {
        string[] lines = PatchFileSystem.SplitLines(detected.Content);
        int updated = 0;
        int braceDepth = 0;

        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].Trim();
            if (trimmed == "{")
            {
                braceDepth++;
                continue;
            }

            if (trimmed == "}")
            {
                if (braceDepth > 0) braceDepth--;
                continue;
            }

            if (braceDepth > 0)
            {
                if (!string.IsNullOrWhiteSpace(trimmed) && !trimmed.StartsWith("//", StringComparison.Ordinal))
                {
                    (int segUpdated, string modifiedLine) = RichTextSegmentHelper.InjectSegments(
                        lines[i],
                        segIndex => translations.TryGetValue($"{keyPrefix}::line:{i}::seg:{segIndex}", out string? t) ? t : null);
                    if (segUpdated > 0)
                    {
                        lines[i] = modifiedLine;
                        updated += segUpdated;
                    }
                }

                continue;
            }

            if (!TryParseLocaleLine(lines[i], out ParsedLocaleLine parsed))
            {
                continue;
            }

            string key = $"{keyPrefix}::line:{i}";
            if (!translations.TryGetValue(key, out string? translated))
            {
                continue;
            }

            lines[i] = parsed.IsQuoted
                ? parsed.Prefix + "\"" + EscapeQuotedValue(translated) + "\"" + parsed.Suffix
                : parsed.Prefix + EscapeUnquotedValue(translated) + parsed.Suffix;
            updated++;
        }

        if (updated == 0)
        {
            return (0, null);
        }

        return (updated, string.Join(detected.NewLine, lines));
    }

    private static bool TryParseLocaleLine(string line, out ParsedLocaleLine parsed)
    {
        parsed = default;

        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        string trimmedStart = line.TrimStart();
        if (trimmedStart.StartsWith("//", StringComparison.Ordinal) ||
            trimmedStart.StartsWith('#') ||
            trimmedStart.StartsWith('<'))
        {
            return false;
        }

        int eqIndex = line.IndexOf('=');
        if (eqIndex <= 0)
        {
            return false;
        }

        ReadOnlySpan<char> keySpan = line.AsSpan(0, eqIndex).Trim();
        if (!IsValidLocaleKey(keySpan) || IsNonTranslatableMetadataKey(keySpan))
        {
            return false;
        }

        int valueStart = eqIndex + 1;
        while (valueStart < line.Length && char.IsWhiteSpace(line[valueStart]))
        {
            valueStart++;
        }

        if (valueStart >= line.Length)
        {
            return false;
        }

        string prefix = line[..valueStart];
        string valueRegion = line[valueStart..];

        if (valueRegion[0] == '"')
        {
            int closeQuoteIndex = FindClosingQuote(valueRegion);
            if (closeQuoteIndex < 0)
            {
                return false;
            }

            string rawValue = valueRegion[1..closeQuoteIndex];
            string unescaped = UnescapeQuotedValue(rawValue);
            if (string.IsNullOrWhiteSpace(unescaped) || IsNumericOnly(unescaped))
            {
                return false;
            }

            string suffix = valueRegion[(closeQuoteIndex + 1)..];
            parsed = new ParsedLocaleLine(prefix, unescaped, suffix, IsQuoted: true);
            return true;
        }

        int trimmedLen = valueRegion.TrimEnd().Length;
        string unquoted = valueRegion[..trimmedLen];
        if (string.IsNullOrWhiteSpace(unquoted) || IsNumericOnly(unquoted))
        {
            return false;
        }

        string unquotedSuffix = valueRegion[trimmedLen..];
        parsed = new ParsedLocaleLine(prefix, unquoted, unquotedSuffix, IsQuoted: false);
        return true;
    }

    private static bool IsValidLocaleKey(ReadOnlySpan<char> key)
    {
        if (key.IsEmpty)
        {
            return false;
        }

        foreach (char c in key)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-' || c == '.'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsNonTranslatableMetadataKey(ReadOnlySpan<char> key)
    {
        return key.EndsWith("_amount", StringComparison.OrdinalIgnoreCase) ||
               key.EndsWith("_time", StringComparison.OrdinalIgnoreCase) ||
               key.EndsWith("_insert_time", StringComparison.OrdinalIgnoreCase) ||
               key.EndsWith("_delay", StringComparison.OrdinalIgnoreCase) ||
               key.EndsWith("_duration", StringComparison.OrdinalIgnoreCase) ||
               key.Contains("_style_", StringComparison.OrdinalIgnoreCase) ||
               key.EndsWith("_style", StringComparison.OrdinalIgnoreCase) ||
               key.Contains("_type_", StringComparison.OrdinalIgnoreCase) ||
               key.EndsWith("_type", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsNumericOnly(string value) =>
        decimal.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out _);

    private static int FindClosingQuote(string valueRegion)
    {
        for (int i = 1; i < valueRegion.Length; i++)
        {
            char c = valueRegion[i];
            if (c == '\\' && i + 1 < valueRegion.Length)
            {
                i++;
                continue;
            }

            if (c == '"')
            {
                return i;
            }
        }

        return -1;
    }

    private static string UnescapeQuotedValue(string rawValue)
    {
        if (!rawValue.Contains('\\'))
        {
            return rawValue;
        }

        var sb = new StringBuilder(rawValue.Length);
        for (int i = 0; i < rawValue.Length; i++)
        {
            if (rawValue[i] == '\\' && i + 1 < rawValue.Length)
            {
                char next = rawValue[i + 1];
                if (next is '"' or '\\')
                {
                    sb.Append(next);
                    i++;
                    continue;
                }
            }

            sb.Append(rawValue[i]);
        }

        return sb.ToString();
    }

    private static string EscapeQuotedValue(string value)
    {
        var sb = new StringBuilder(value.Length + 8);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '"')
            {
                sb.Append("\\\"");
            }
            else if (c == '\\')
            {
                bool escapesDelimiter = i + 1 >= value.Length || value[i + 1] is '"' or '\\';
                sb.Append(escapesDelimiter ? "\\\\" : "\\");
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

    private static string EscapeUnquotedValue(string value) =>
        value.Replace("\r\n", "\\n", StringComparison.Ordinal)
            .Replace("\r", "\\n", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal);

    private static bool IsLocaleEntryPath(string normalizedPath)
    {
        if (!normalizedPath.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        foreach (string prefix in LocalePathPrefixes)
        {
            if (normalizedPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsIgnoredFileName(string fileName) =>
        fileName.Equals(BackupManager.ManifestFileName, StringComparison.OrdinalIgnoreCase) ||
        fileName.EndsWith(BackupManager.BackupExtension, StringComparison.OrdinalIgnoreCase);

    private static CompressionLevel DetectCompressionLevel(ZipArchiveEntry entry) =>
        entry.Length > 0 && entry.CompressedLength == entry.Length
            ? CompressionLevel.NoCompression
            : CompressionLevel.Optimal;

    private static byte[] ReadZipEntryBytes(ZipArchiveEntry entry)
    {
        using Stream stream = entry.Open();
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    private static bool IsArchiveOrIoException(Exception ex) =>
        ex is InvalidDataException or IOException or UnauthorizedAccessException;

    private readonly record struct TargetFile(string RelativePath, string FullPath, bool IsArchive);

    private readonly record struct ParsedLocaleLine(string Prefix, string Value, string Suffix, bool IsQuoted);
}
