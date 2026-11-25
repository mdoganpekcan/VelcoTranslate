using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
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

    private static readonly JsonDocumentOptions JsonParseOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly JsonSerializerOptions JsonWriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public string EngineName => "Generic Text";

    public int Priority => 10;

    public GameDetectionResult Detect(string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
        {
            return new GameDetectionResult(false, EngineName, "Directory not found.", 0, Array.Empty<string>());
        }

        string fullGameDir = Path.GetFullPath(gameDirectory);
        List<(string RelativePath, string FullPath)> targetFiles = EnumerateSupportedFiles(fullGameDir);

        if (targetFiles.Count == 0)
        {
            return new GameDetectionResult(false, EngineName, "No supported text files found.", 0, Array.Empty<string>());
        }

        int estimatedEntries = 0;
        var relativePaths = new List<string>(targetFiles.Count);

        foreach ((string relPath, string fullPath) in targetFiles)
        {
            relativePaths.Add(relPath);
            try
            {
                var extracted = new List<PatchEntry>();
                ExtractFile(fullPath, relPath, extracted);
                estimatedEntries += extracted.Count;
            }
            catch
            {
                // Skip unreadable or malformed files during detection estimation.
            }
        }

        return new GameDetectionResult(
            true,
            EngineName,
            $"Detected {relativePaths.Count} generic text file(s).",
            estimatedEntries,
            relativePaths);
    }

    public IReadOnlyList<PatchEntry> Extract(string gameDirectory, IReadOnlyList<string>? explicitFiles = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);

        string fullGameDir = Path.GetFullPath(gameDirectory);
        List<(string RelativePath, string FullPath)> files = ResolveTargetFiles(fullGameDir, explicitFiles);
        var entries = new List<PatchEntry>();

        foreach ((string relPath, string fullPath) in files)
        {
            ExtractFile(fullPath, relPath, entries);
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
        List<(string RelativePath, string FullPath)> files = ResolveTargetFiles(fullGameDir, explicitFiles);

        int totalUpdated = 0;
        foreach ((string relPath, string fullPath) in files)
        {
            totalUpdated += InjectFile(fullPath, relPath, translations);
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

        var result = new List<(string RelativePath, string FullPath)>(explicitFiles.Count);
        foreach (string relativePath in explicitFiles)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                continue;
            }

            string fullPath = ResolveSafePath(fullGameDir, relativePath);
            if (!File.Exists(fullPath))
            {
                continue;
            }

            string canonicalRel = NormalizeRelativePath(Path.GetRelativePath(fullGameDir, fullPath));
            result.Add((canonicalRel, fullPath));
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
            string fileName = Path.GetFileName(fullPath);
            if (fileName.Equals(BackupManager.ManifestFileName, StringComparison.OrdinalIgnoreCase) ||
                fileName.EndsWith(BackupManager.BackupExtension, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string relPath = NormalizeRelativePath(Path.GetRelativePath(fullGameDir, fullPath));
            if (relPath.StartsWith(".git/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string ext = Path.GetExtension(fullPath);
            if (SupportedExtensions.Contains(ext))
            {
                result.Add((relPath, fullPath));
            }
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
                ExtractJson(detected.Content, relPath, entries);
                break;
            case ".txt":
                ExtractTxt(detected.Content, relPath, entries);
                break;
            case ".csv":
                ExtractCsv(detected.Content, relPath, entries);
                break;
            case ".po":
                ExtractPo(detected.Content, relPath, entries);
                break;
            case ".xml":
                ExtractXml(detected.Content, relPath, entries);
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
            ".json" => InjectJson(detected, relPath, translations),
            ".txt" => InjectTxt(detected, relPath, translations),
            ".csv" => InjectCsv(detected, relPath, translations),
            ".po" => InjectPo(detected, relPath, translations),
            ".xml" => InjectXml(detected, relPath, translations),
            _ => (0, null)
        };

        if (updated > 0 && modifiedContent is not null)
        {
            byte[] encoded = EncodingHelper.EncodeBytes(modifiedContent, detected.Encoding);
            WriteBytesAtomically(fullPath, encoded);
        }

        return updated;
    }

    // -------------------------------------------------------------------------
    // JSON (.json)
    // -------------------------------------------------------------------------

    private static void ExtractJson(string content, string relPath, List<PatchEntry> entries)
    {
        JsonNode? root = JsonNode.Parse(content, documentOptions: JsonParseOptions);
        if (root is null)
        {
            return;
        }

        TraverseJsonForExtract(root, "$", relPath, entries);
    }

    private static void TraverseJsonForExtract(JsonNode? node, string path, string relPath, List<PatchEntry> entries)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (KeyValuePair<string, JsonNode?> kvp in obj)
                {
                    TraverseJsonForExtract(kvp.Value, $"{path}.{kvp.Key}", relPath, entries);
                }
                break;

            case JsonArray arr:
                for (int i = 0; i < arr.Count; i++)
                {
                    TraverseJsonForExtract(arr[i], $"{path}[{i}]", relPath, entries);
                }
                break;

            case JsonValue val when val.TryGetValue<string>(out string? str) && !string.IsNullOrWhiteSpace(str):
                entries.Add(new PatchEntry($"{relPath}::{path}", str, relPath));
                break;
        }
    }

    private static (int Updated, string? Content) InjectJson(
        DetectedFileText detected,
        string relPath,
        IReadOnlyDictionary<string, string> translations)
    {
        JsonNode? root = JsonNode.Parse(detected.Content, documentOptions: JsonParseOptions);
        if (root is null)
        {
            return (0, null);
        }

        int updated = 0;
        if (root is JsonValue rootVal && rootVal.TryGetValue<string>(out string? rootStr) && !string.IsNullOrWhiteSpace(rootStr))
        {
            string rootKey = $"{relPath}::$";
            if (translations.TryGetValue(rootKey, out string? translatedRoot))
            {
                root = JsonValue.Create(translatedRoot);
                updated = 1;
            }
        }
        else
        {
            updated = TraverseJsonForInject(root, "$", relPath, translations);
        }

        if (updated == 0 || root is null)
        {
            return (0, null);
        }

        string json = root.ToJsonString(JsonWriteOptions);
        json = NormalizeNewLines(json, detected.NewLine);
        return (updated, json);
    }

    private static int TraverseJsonForInject(
        JsonNode node,
        string path,
        string relPath,
        IReadOnlyDictionary<string, string> translations)
    {
        int updated = 0;

        if (node is JsonObject obj)
        {
            // Snapshot keys so we can safely replace property values during iteration.
            var keys = obj.Select(kvp => kvp.Key).ToList();
            foreach (string propName in keys)
            {
                JsonNode? child = obj[propName];
                string childPath = $"{path}.{propName}";

                if (child is JsonValue val && val.TryGetValue<string>(out string? str) && !string.IsNullOrWhiteSpace(str))
                {
                    string entryKey = $"{relPath}::{childPath}";
                    if (translations.TryGetValue(entryKey, out string? translated))
                    {
                        obj[propName] = JsonValue.Create(translated);
                        updated++;
                    }
                }
                else if (child is not null)
                {
                    updated += TraverseJsonForInject(child, childPath, relPath, translations);
                }
            }
        }
        else if (node is JsonArray arr)
        {
            for (int i = 0; i < arr.Count; i++)
            {
                JsonNode? child = arr[i];
                string childPath = $"{path}[{i}]";

                if (child is JsonValue val && val.TryGetValue<string>(out string? str) && !string.IsNullOrWhiteSpace(str))
                {
                    string entryKey = $"{relPath}::{childPath}";
                    if (translations.TryGetValue(entryKey, out string? translated))
                    {
                        arr[i] = JsonValue.Create(translated);
                        updated++;
                    }
                }
                else if (child is not null)
                {
                    updated += TraverseJsonForInject(child, childPath, relPath, translations);
                }
            }
        }

        return updated;
    }

    // -------------------------------------------------------------------------
    // TXT (.txt)
    // -------------------------------------------------------------------------

    private static void ExtractTxt(string content, string relPath, List<PatchEntry> entries)
    {
        string[] lines = SplitLines(content);

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (IsSkippableTxtLine(line))
            {
                continue;
            }

            int eqIndex = line.IndexOf('=');
            string value = eqIndex > 0 ? line[(eqIndex + 1)..] : line;
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            entries.Add(new PatchEntry($"{relPath}::line:{i}", value, relPath));
        }
    }

    private static (int Updated, string? Content) InjectTxt(
        DetectedFileText detected,
        string relPath,
        IReadOnlyDictionary<string, string> translations)
    {
        string[] lines = SplitLines(detected.Content);
        int updated = 0;

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (IsSkippableTxtLine(line))
            {
                continue;
            }

            string key = $"{relPath}::line:{i}";
            if (!translations.TryGetValue(key, out string? translated))
            {
                continue;
            }

            int eqIndex = line.IndexOf('=');
            lines[i] = eqIndex > 0 ? line[..(eqIndex + 1)] + translated : translated;
            updated++;
        }

        if (updated == 0)
        {
            return (0, null);
        }

        return (updated, string.Join(detected.NewLine, lines));
    }

    private static bool IsSkippableTxtLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return true;
        }

        string trimmed = line.TrimStart();
        return trimmed.StartsWith('#') || trimmed.StartsWith(';');
    }

    // -------------------------------------------------------------------------
    // CSV (.csv) — RFC-4180
    // -------------------------------------------------------------------------

    private static void ExtractCsv(string content, string relPath, List<PatchEntry> entries)
    {
        (List<List<string>> rows, _) = ParseCsv(content);
        if (rows.Count == 0)
        {
            return;
        }

        int startRow = rows.Count > 1 ? 1 : 0;
        for (int r = startRow; r < rows.Count; r++)
        {
            List<string> row = rows[r];
            int startCol = row.Count > 1 ? 1 : 0;

            for (int c = startCol; c < row.Count; c++)
            {
                string cell = row[c];
                if (string.IsNullOrWhiteSpace(cell) || IsPurelyNumeric(cell))
                {
                    continue;
                }

                entries.Add(new PatchEntry($"{relPath}::row:{r}:col:{c}", cell, relPath));
            }
        }
    }

    private static (int Updated, string? Content) InjectCsv(
        DetectedFileText detected,
        string relPath,
        IReadOnlyDictionary<string, string> translations)
    {
        (List<List<string>> rows, bool hasTrailingNewLine) = ParseCsv(detected.Content);
        if (rows.Count == 0)
        {
            return (0, null);
        }

        int updated = 0;
        int startRow = rows.Count > 1 ? 1 : 0;

        for (int r = startRow; r < rows.Count; r++)
        {
            List<string> row = rows[r];
            int startCol = row.Count > 1 ? 1 : 0;

            for (int c = startCol; c < row.Count; c++)
            {
                string key = $"{relPath}::row:{r}:col:{c}";
                if (translations.TryGetValue(key, out string? translated))
                {
                    row[c] = translated;
                    updated++;
                }
            }
        }

        if (updated == 0)
        {
            return (0, null);
        }

        string serialized = SerializeCsv(rows, detected.NewLine, hasTrailingNewLine);
        return (updated, serialized);
    }

    private static (List<List<string>> Rows, bool HasTrailingNewLine) ParseCsv(string content)
    {
        var rows = new List<List<string>>();
        if (string.IsNullOrEmpty(content))
        {
            return (rows, false);
        }

        bool hasTrailingNewLine = content.EndsWith("\r\n", StringComparison.Ordinal) || content.EndsWith('\n');
        var currentRow = new List<string>();
        var currentField = new StringBuilder();
        bool inQuotes = false;
        int i = 0;

        while (i < content.Length)
        {
            char ch = content[i];

            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < content.Length && content[i + 1] == '"')
                    {
                        currentField.Append('"');
                        i += 2;
                    }
                    else
                    {
                        inQuotes = false;
                        i++;
                    }
                }
                else
                {
                    currentField.Append(ch);
                    i++;
                }
            }
            else
            {
                if (ch == '"' && currentField.Length == 0)
                {
                    inQuotes = true;
                    i++;
                }
                else if (ch == ',')
                {
                    currentRow.Add(currentField.ToString());
                    currentField.Clear();
                    i++;
                }
                else if (ch == '\r' || ch == '\n')
                {
                    currentRow.Add(currentField.ToString());
                    currentField.Clear();
                    rows.Add(currentRow);
                    currentRow = new List<string>();

                    if (ch == '\r' && i + 1 < content.Length && content[i + 1] == '\n')
                    {
                        i += 2;
                    }
                    else
                    {
                        i++;
                    }
                }
                else
                {
                    currentField.Append(ch);
                    i++;
                }
            }
        }

        if (currentField.Length > 0 || currentRow.Count > 0)
        {
            currentRow.Add(currentField.ToString());
            rows.Add(currentRow);
        }

        return (rows, hasTrailingNewLine);
    }

    private static string SerializeCsv(List<List<string>> rows, string newLine, bool hasTrailingNewLine)
    {
        var sb = new StringBuilder();
        for (int r = 0; r < rows.Count; r++)
        {
            if (r > 0)
            {
                sb.Append(newLine);
            }

            List<string> row = rows[r];
            for (int c = 0; c < row.Count; c++)
            {
                if (c > 0)
                {
                    sb.Append(',');
                }

                sb.Append(EscapeCsvField(row[c]));
            }
        }

        if (hasTrailingNewLine && rows.Count > 0)
        {
            sb.Append(newLine);
        }

        return sb.ToString();
    }

    private static string EscapeCsvField(string field)
    {
        if (field.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0)
        {
            return "\"" + field.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        }

        return field;
    }

    private static bool IsPurelyNumeric(string value)
    {
        string trimmed = value.Trim();
        return double.TryParse(
            trimmed,
            System.Globalization.NumberStyles.Number,
            System.Globalization.CultureInfo.InvariantCulture,
            out _);
    }

    // -------------------------------------------------------------------------
    // PO (.po) — GNU Gettext
    // -------------------------------------------------------------------------

    private sealed record PoBlock(int EntryIndex, string MsgId, int MsgStrStartLine, int MsgStrEndLine);

    private static void ExtractPo(string content, string relPath, List<PatchEntry> entries)
    {
        string[] lines = SplitLines(content);
        List<PoBlock> blocks = ParsePoBlocks(lines);

        foreach (PoBlock block in blocks)
        {
            if (string.IsNullOrEmpty(block.MsgId))
            {
                continue;
            }

            entries.Add(new PatchEntry($"{relPath}::po:{block.EntryIndex}", block.MsgId, relPath));
        }
    }

    private static (int Updated, string? Content) InjectPo(
        DetectedFileText detected,
        string relPath,
        IReadOnlyDictionary<string, string> translations)
    {
        string[] lines = SplitLines(detected.Content);
        List<PoBlock> blocks = ParsePoBlocks(lines);

        var replacements = new Dictionary<int, (int EndLine, string NewLineText)>();
        int updated = 0;

        foreach (PoBlock block in blocks)
        {
            if (string.IsNullOrEmpty(block.MsgId))
            {
                continue;
            }

            string key = $"{relPath}::po:{block.EntryIndex}";
            if (translations.TryGetValue(key, out string? translated))
            {
                replacements[block.MsgStrStartLine] = (block.MsgStrEndLine, $"msgstr \"{EscapePoString(translated)}\"");
                updated++;
            }
        }

        if (updated == 0)
        {
            return (0, null);
        }

        var outputLines = new List<string>(lines.Length);
        int i = 0;
        while (i < lines.Length)
        {
            if (replacements.TryGetValue(i, out (int EndLine, string NewLineText) rep))
            {
                outputLines.Add(rep.NewLineText);
                i = rep.EndLine + 1;
            }
            else
            {
                outputLines.Add(lines[i]);
                i++;
            }
        }

        return (updated, string.Join(detected.NewLine, outputLines));
    }

    private static List<PoBlock> ParsePoBlocks(string[] lines)
    {
        var blocks = new List<PoBlock>();
        int entryIndex = 0;
        int i = 0;

        while (i < lines.Length)
        {
            string trimmed = lines[i].Trim();
            if (!trimmed.StartsWith("msgid ", StringComparison.Ordinal))
            {
                i++;
                continue;
            }

            var msgIdBuilder = new StringBuilder();
            if (TryExtractQuotedPoLiteral(trimmed["msgid ".Length..], out string firstPart))
            {
                msgIdBuilder.Append(UnescapePoString(firstPart));
            }

            i++;
            while (i < lines.Length && TryExtractQuotedPoLiteral(lines[i].Trim(), out string contPart))
            {
                msgIdBuilder.Append(UnescapePoString(contPart));
                i++;
            }

            if (i < lines.Length && lines[i].Trim().StartsWith("msgstr ", StringComparison.Ordinal))
            {
                int msgStrStart = i;
                int msgStrEnd = i;
                i++;

                while (i < lines.Length && TryExtractQuotedPoLiteral(lines[i].Trim(), out _))
                {
                    msgStrEnd = i;
                    i++;
                }

                blocks.Add(new PoBlock(entryIndex++, msgIdBuilder.ToString(), msgStrStart, msgStrEnd));
            }
        }

        return blocks;
    }

    private static bool TryExtractQuotedPoLiteral(string text, out string inner)
    {
        string trimmed = text.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
        {
            inner = trimmed[1..^1];
            return true;
        }

        inner = string.Empty;
        return false;
    }

    private static string UnescapePoString(string escaped)
    {
        var sb = new StringBuilder(escaped.Length);
        for (int i = 0; i < escaped.Length; i++)
        {
            if (escaped[i] == '\\' && i + 1 < escaped.Length)
            {
                char next = escaped[++i];
                sb.Append(next switch
                {
                    'n' => '\n',
                    'r' => '\r',
                    't' => '\t',
                    '"' => '"',
                    '\\' => '\\',
                    _ => next
                });
            }
            else
            {
                sb.Append(escaped[i]);
            }
        }

        return sb.ToString();
    }

    private static string EscapePoString(string raw)
    {
        return raw
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\t", "\\t", StringComparison.Ordinal);
    }

    // -------------------------------------------------------------------------
    // XML (.xml) — XDocument leaf text nodes
    // -------------------------------------------------------------------------

    private static void ExtractXml(string content, string relPath, List<PatchEntry> entries)
    {
        XDocument doc = XDocument.Parse(content, LoadOptions.PreserveWhitespace);
        if (doc.Root is null)
        {
            return;
        }

        TraverseXmlForExtract(doc.Root, $"/{doc.Root.Name.LocalName}[0]", relPath, entries);
    }

    private static void TraverseXmlForExtract(XElement element, string path, string relPath, List<PatchEntry> entries)
    {
        if (!element.HasElements)
        {
            if (!string.IsNullOrWhiteSpace(element.Value))
            {
                entries.Add(new PatchEntry($"{relPath}::xml:{path}", element.Value, relPath));
            }

            return;
        }

        int childIndex = 0;
        foreach (XElement child in element.Elements())
        {
            TraverseXmlForExtract(child, $"{path}/{child.Name.LocalName}[{childIndex}]", relPath, entries);
            childIndex++;
        }
    }

    private static (int Updated, string? Content) InjectXml(
        DetectedFileText detected,
        string relPath,
        IReadOnlyDictionary<string, string> translations)
    {
        XDocument doc = XDocument.Parse(detected.Content, LoadOptions.PreserveWhitespace);
        if (doc.Root is null)
        {
            return (0, null);
        }

        int updated = TraverseXmlForInject(doc.Root, $"/{doc.Root.Name.LocalName}[0]", relPath, translations);
        if (updated == 0)
        {
            return (0, null);
        }

        string body = doc.ToString(SaveOptions.DisableFormatting);
        string serialized = doc.Declaration is not null
            ? doc.Declaration.ToString() + detected.NewLine + body
            : body;

        serialized = NormalizeNewLines(serialized, detected.NewLine);
        if (detected.Content.EndsWith('\n') && !serialized.EndsWith('\n'))
        {
            serialized += detected.NewLine;
        }

        return (updated, serialized);
    }

    private static int TraverseXmlForInject(
        XElement element,
        string path,
        string relPath,
        IReadOnlyDictionary<string, string> translations)
    {
        if (!element.HasElements)
        {
            string key = $"{relPath}::xml:{path}";
            if (!string.IsNullOrWhiteSpace(element.Value) && translations.TryGetValue(key, out string? translated))
            {
                element.Value = translated;
                return 1;
            }

            return 0;
        }

        int updated = 0;
        int childIndex = 0;
        foreach (XElement child in element.Elements())
        {
            updated += TraverseXmlForInject(child, $"{path}/{child.Name.LocalName}[{childIndex}]", relPath, translations);
            childIndex++;
        }

        return updated;
    }

    // -------------------------------------------------------------------------
    // Shared Utilities
    // -------------------------------------------------------------------------

    private static string[] SplitLines(string content) =>
        content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    private static string NormalizeNewLines(string text, string targetNewLine)
    {
        string lf = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        return targetNewLine == "\n" ? lf : lf.Replace("\n", targetNewLine, StringComparison.Ordinal);
    }

    private static string NormalizeRelativePath(string relativePath) =>
        relativePath.Replace('\\', '/').TrimStart('/');

    private static string ResolveSafePath(string fullGameDir, string relativePath)
    {
        string combined = Path.GetFullPath(Path.Combine(fullGameDir, relativePath));
        string normalizedRoot = fullGameDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;

        if (!combined.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Path '{relativePath}' resolves outside the game directory.");
        }

        return combined;
    }

    private static void WriteBytesAtomically(string targetPath, byte[] bytes)
    {
        string? dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPath = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(tempPath, bytes);
            File.Move(tempPath, targetPath, overwrite: true);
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
}
