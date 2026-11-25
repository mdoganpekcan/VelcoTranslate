using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using VelcoTranslate.Core.Diagnostics;
using VelcoTranslate.Core.Patching.Models;

namespace VelcoTranslate.Core.Patching.Handlers;

public sealed class CryEnginePakHandler : IGamePatchHandler
{
    private static readonly XmlReaderSettings SafeXmlReaderSettings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null
    };

    public string EngineName => "CryEngine (.pak)";

    public int Priority => 90;

    public GameDetectionResult Detect(string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
        {
            return new GameDetectionResult(false, EngineName, "Directory not found.", 0, Array.Empty<string>());
        }

        string fullGameDir = Path.GetFullPath(gameDirectory);
        List<TargetArchive> candidates = EnumerateCandidatePaks(fullGameDir);

        int estimatedEntries = 0;
        var validFiles = new List<string>(candidates.Count);

        foreach (TargetArchive candidate in candidates)
        {
            try
            {
                var extracted = new List<PatchEntry>();
                ExtractFromArchive(candidate.FullPath, candidate.RelativePath, extracted);

                if (extracted.Count > 0)
                {
                    Log.Info("PATCHER", $"[CRYENGINE] Detected target='{candidate.RelativePath}' entries={extracted.Count}");
                    validFiles.Add(candidate.RelativePath);
                    estimatedEntries += extracted.Count;
                }
            }
            catch (Exception ex) when (IsArchiveOrParseException(ex))
            {
                Log.Warn("PATCHER", $"[TRACE][CRYENGINE] Target='{candidate.RelativePath}' skipped due to {ex.GetType().Name}: {ex.Message}");
            }
        }

        if (validFiles.Count == 0)
        {
            return new GameDetectionResult(false, EngineName, "No CryEngine localization .pak archives found.", 0, Array.Empty<string>());
        }

        return new GameDetectionResult(
            true,
            EngineName,
            $"Detected {validFiles.Count} CryEngine localization archive(s).",
            estimatedEntries,
            validFiles);
    }

    public IReadOnlyList<PatchEntry> Extract(string gameDirectory, IReadOnlyList<string>? explicitFiles = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);

        string fullGameDir = Path.GetFullPath(gameDirectory);
        bool isExplicit = explicitFiles is not null;
        List<TargetArchive> targets = ResolveTargets(fullGameDir, explicitFiles);
        var entries = new List<PatchEntry>();

        foreach (TargetArchive target in targets)
        {
            try
            {
                ExtractFromArchive(target.FullPath, target.RelativePath, entries);
            }
            catch (Exception ex) when (!isExplicit && IsArchiveOrParseException(ex))
            {
                // Skip non-ZIP / malformed .pak archives during directory-wide scans.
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
        List<TargetArchive> targets = ResolveTargets(fullGameDir, explicitFiles);

        int totalUpdated = 0;
        foreach (TargetArchive target in targets)
        {
            try
            {
                totalUpdated += InjectArchive(target.FullPath, target.RelativePath, translations);
            }
            catch (Exception ex) when (!isExplicit && IsArchiveOrParseException(ex))
            {
                // Skip non-ZIP / malformed .pak archives during directory-wide scans.
            }
        }

        return totalUpdated;
    }

    private static List<TargetArchive> ResolveTargets(string fullGameDir, IReadOnlyList<string>? explicitFiles)
    {
        if (explicitFiles is null)
        {
            return EnumerateCandidatePaks(fullGameDir);
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<TargetArchive>(explicitFiles.Count);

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

            if (!Path.GetExtension(fullPath).Equals(".pak", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string canonicalRel = PatchFileSystem.NormalizeRelativePath(Path.GetRelativePath(fullGameDir, fullPath));
            if (seen.Add(canonicalRel))
            {
                result.Add(new TargetArchive(canonicalRel, fullPath));
            }
        }

        return result;
    }

    private static List<TargetArchive> EnumerateCandidatePaks(string fullGameDir)
    {
        var result = new List<TargetArchive>();
        if (!Directory.Exists(fullGameDir))
        {
            return result;
        }

        foreach (string fullPath in Directory.EnumerateFiles(fullGameDir, "*.pak", SearchOption.AllDirectories))
        {
            string fileName = Path.GetFileName(fullPath);
            if (IsIgnoredFileName(fileName))
            {
                continue;
            }

            string relPath = PatchFileSystem.NormalizeRelativePath(Path.GetRelativePath(fullGameDir, fullPath));
            if (relPath.StartsWith(".git/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!IsCandidatePakPath(relPath, fileName))
            {
                continue;
            }

            result.Add(new TargetArchive(relPath, fullPath));
        }

        result.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.RelativePath, b.RelativePath));
        return result;
    }

    private static bool IsCandidatePakPath(string normalizedRelPath, string fileName)
    {
        string lowerPath = normalizedRelPath.ToLowerInvariant();
        string lowerName = fileName.ToLowerInvariant();

        if (lowerName.Contains("english", StringComparison.Ordinal))
        {
            return true;
        }

        bool inLocaleFolder =
            lowerPath.Contains("/localized/", StringComparison.Ordinal) ||
            lowerPath.StartsWith("localized/", StringComparison.Ordinal) ||
            lowerPath.Contains("/languages/", StringComparison.Ordinal) ||
            lowerPath.StartsWith("languages/", StringComparison.Ordinal);

        return inLocaleFolder && lowerName.Contains("xml", StringComparison.Ordinal);
    }

    private static void ExtractFromArchive(string pakFullPath, string archiveRelPath, List<PatchEntry> entries)
    {
        using var zip = ZipFile.OpenRead(pakFullPath);

        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            string normalizedEntryPath = PatchFileSystem.NormalizeRelativePath(entry.FullName);
            if (!IsTranslatableXmlEntry(normalizedEntryPath))
            {
                continue;
            }

            byte[] rawBytes = ReadZipEntryBytes(entry);
            if (rawBytes.Length == 0)
            {
                continue;
            }

            string keyPrefix = $"{archiveRelPath}::{normalizedEntryPath}";

            if (CryXmlBinaryDocument.IsCryXmlB(rawBytes))
            {
                CryXmlBinaryDocument binaryDoc = CryXmlBinaryDocument.Parse(rawBytes);
                ExtractFromCryXmlB(binaryDoc, keyPrefix, archiveRelPath, entries);
            }
            else
            {
                DetectedFileText detected = EncodingHelper.DecodeBytes(rawBytes);
                ExtractFromTextXml(detected.Content, keyPrefix, archiveRelPath, entries);
            }
        }
    }

    private static int InjectArchive(
        string pakFullPath,
        string archiveRelPath,
        IReadOnlyDictionary<string, string> translations)
    {
        var updatedEntryBytes = new Dictionary<int, byte[]>();
        int archiveUpdated = 0;

        using (var sourceZip = ZipFile.OpenRead(pakFullPath))
        {
            for (int i = 0; i < sourceZip.Entries.Count; i++)
            {
                ZipArchiveEntry entry = sourceZip.Entries[i];
                string normalizedEntryPath = PatchFileSystem.NormalizeRelativePath(entry.FullName);
                if (!IsTranslatableXmlEntry(normalizedEntryPath))
                {
                    continue;
                }

                byte[] rawBytes = ReadZipEntryBytes(entry);
                if (rawBytes.Length == 0)
                {
                    continue;
                }

                string keyPrefix = $"{archiveRelPath}::{normalizedEntryPath}";

                if (CryXmlBinaryDocument.IsCryXmlB(rawBytes))
                {
                    CryXmlBinaryDocument binaryDoc = CryXmlBinaryDocument.Parse(rawBytes);
                    int updated = InjectIntoCryXmlB(binaryDoc, keyPrefix, translations);
                    if (updated > 0)
                    {
                        updatedEntryBytes[i] = binaryDoc.Serialize();
                        archiveUpdated += updated;
                    }
                }
                else
                {
                    DetectedFileText detected = EncodingHelper.DecodeBytes(rawBytes);
                    (int updated, string? modifiedContent) = InjectIntoTextXml(detected, keyPrefix, translations);
                    if (updated > 0 && modifiedContent is not null)
                    {
                        updatedEntryBytes[i] = EncodingHelper.EncodeBytes(modifiedContent, detected.Encoding);
                        archiveUpdated += updated;
                    }
                }
            }
        }

        if (archiveUpdated == 0)
        {
            return 0;
        }

        RebuildArchiveAtomically(pakFullPath, updatedEntryBytes);
        return archiveUpdated;
    }

    private static void RebuildArchiveAtomically(string pakFullPath, Dictionary<int, byte[]> updatedEntryBytes)
    {
        string tempPath = pakFullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";

        try
        {
            using (var sourceZip = ZipFile.OpenRead(pakFullPath))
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

            File.Move(tempPath, pakFullPath, overwrite: true);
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

    // -------------------------------------------------------------------------
    // CryXmlB extraction & injection (Workbook SpreadsheetML + Tables flat rows)
    // -------------------------------------------------------------------------

    private static void ExtractFromCryXmlB(
        CryXmlBinaryDocument doc,
        string keyPrefix,
        string archiveRelPath,
        List<PatchEntry> entries)
    {
        if (doc.NodeCount == 0)
        {
            return;
        }

        string rootTag = doc.GetTag(0);
        if (rootTag.Equals("Tables", StringComparison.OrdinalIgnoreCase))
        {
            ExtractCryXmlBFlatTables(doc, keyPrefix, archiveRelPath, entries);
        }
        else if (rootTag.Equals("Workbook", StringComparison.OrdinalIgnoreCase))
        {
            ExtractCryXmlBWorkbook(doc, keyPrefix, archiveRelPath, entries);
        }
    }

    private static int InjectIntoCryXmlB(
        CryXmlBinaryDocument doc,
        string keyPrefix,
        IReadOnlyDictionary<string, string> translations)
    {
        if (doc.NodeCount == 0)
        {
            return 0;
        }

        string rootTag = doc.GetTag(0);
        if (rootTag.Equals("Tables", StringComparison.OrdinalIgnoreCase))
        {
            return InjectCryXmlBFlatTables(doc, keyPrefix, translations);
        }

        if (rootTag.Equals("Workbook", StringComparison.OrdinalIgnoreCase))
        {
            return InjectCryXmlBWorkbook(doc, keyPrefix, translations);
        }

        return 0;
    }

    private static void ExtractCryXmlBFlatTables(
        CryXmlBinaryDocument doc,
        string keyPrefix,
        string archiveRelPath,
        List<PatchEntry> entries)
    {
        for (int t = 0; t < doc.NodeCount; t++)
        {
            if (!doc.GetTag(t).Equals("Table", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            int keyCol = -1;
            int origCol = -1;
            int transCol = -1;
            int rowIndex = 0;

            foreach (int childIdx in doc.GetChildren(t))
            {
                if (!doc.GetTag(childIdx).Equals("Row", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string content = doc.GetContent(childIdx);
                int currentRowIndex = rowIndex++;
                if (string.IsNullOrEmpty(content))
                {
                    continue;
                }

                string[] cols = content.Split('\n');
                if (keyCol < 0)
                {
                    if (TryDetectFlatHeaderColumns(cols, out keyCol, out origCol, out transCol))
                    {
                        continue;
                    }

                    continue;
                }

                if (!TrySelectFlatRow(cols, keyCol, origCol, transCol, out string keyId, out int activeCol))
                {
                    continue;
                }

                string text = cols[activeCol];
                if (!IsTranslatableText(text))
                {
                    continue;
                }

                entries.Add(new PatchEntry($"{keyPrefix}::row:{currentRowIndex}::{keyId}", text, archiveRelPath));
            }
        }
    }

    private static int InjectCryXmlBFlatTables(
        CryXmlBinaryDocument doc,
        string keyPrefix,
        IReadOnlyDictionary<string, string> translations)
    {
        int updated = 0;

        for (int t = 0; t < doc.NodeCount; t++)
        {
            if (!doc.GetTag(t).Equals("Table", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            int keyCol = -1;
            int origCol = -1;
            int transCol = -1;
            int rowIndex = 0;

            foreach (int childIdx in doc.GetChildren(t))
            {
                if (!doc.GetTag(childIdx).Equals("Row", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string content = doc.GetContent(childIdx);
                int currentRowIndex = rowIndex++;
                if (string.IsNullOrEmpty(content))
                {
                    continue;
                }

                string[] cols = content.Split('\n');
                if (keyCol < 0)
                {
                    TryDetectFlatHeaderColumns(cols, out keyCol, out origCol, out transCol);
                    continue;
                }

                if (!TrySelectFlatRow(cols, keyCol, origCol, transCol, out string keyId, out int activeCol))
                {
                    continue;
                }

                if (!IsTranslatableText(cols[activeCol]))
                {
                    continue;
                }

                string entryKey = $"{keyPrefix}::row:{currentRowIndex}::{keyId}";
                if (!translations.TryGetValue(entryKey, out string? translated))
                {
                    continue;
                }

                cols[activeCol] = SanitizeFlatCellText(translated);
                doc.SetContent(childIdx, string.Join('\n', cols));
                updated++;
            }
        }

        return updated;
    }

    private static void ExtractCryXmlBWorkbook(
        CryXmlBinaryDocument doc,
        string keyPrefix,
        string archiveRelPath,
        List<PatchEntry> entries)
    {
        for (int t = 0; t < doc.NodeCount; t++)
        {
            if (!doc.GetTag(t).Equals("Table", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            int keyCol = -1;
            int origCol = -1;
            int transCol = -1;
            int rowIndex = 0;

            foreach (int rowIdx in doc.GetChildren(t))
            {
                if (!doc.GetTag(rowIdx).Equals("Row", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                int currentRowIndex = rowIndex++;
                Dictionary<int, int> colToTargetNode = MapCryXmlBRowCells(doc, rowIdx);
                if (colToTargetNode.Count == 0)
                {
                    continue;
                }

                if (keyCol < 0)
                {
                    TryDetectSpreadsheetHeaderColumns(
                        colToTargetNode,
                        nodeIdx => doc.GetContent(nodeIdx),
                        out keyCol,
                        out origCol,
                        out transCol);
                    continue;
                }

                if (!TrySelectSpreadsheetTarget(
                        colToTargetNode,
                        nodeIdx => doc.GetContent(nodeIdx),
                        keyCol,
                        origCol,
                        transCol,
                        out string keyId,
                        out int targetNodeIdx,
                        out string sourceText))
                {
                    continue;
                }

                entries.Add(new PatchEntry($"{keyPrefix}::row:{currentRowIndex}::{keyId}", sourceText, archiveRelPath));
            }
        }
    }

    private static int InjectCryXmlBWorkbook(
        CryXmlBinaryDocument doc,
        string keyPrefix,
        IReadOnlyDictionary<string, string> translations)
    {
        int updated = 0;

        for (int t = 0; t < doc.NodeCount; t++)
        {
            if (!doc.GetTag(t).Equals("Table", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            int keyCol = -1;
            int origCol = -1;
            int transCol = -1;
            int rowIndex = 0;

            foreach (int rowIdx in doc.GetChildren(t))
            {
                if (!doc.GetTag(rowIdx).Equals("Row", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                int currentRowIndex = rowIndex++;
                Dictionary<int, int> colToTargetNode = MapCryXmlBRowCells(doc, rowIdx);
                if (colToTargetNode.Count == 0)
                {
                    continue;
                }

                if (keyCol < 0)
                {
                    TryDetectSpreadsheetHeaderColumns(
                        colToTargetNode,
                        nodeIdx => doc.GetContent(nodeIdx),
                        out keyCol,
                        out origCol,
                        out transCol);
                    continue;
                }

                if (!TrySelectSpreadsheetTarget(
                        colToTargetNode,
                        nodeIdx => doc.GetContent(nodeIdx),
                        keyCol,
                        origCol,
                        transCol,
                        out string keyId,
                        out int targetNodeIdx,
                        out _))
                {
                    continue;
                }

                string entryKey = $"{keyPrefix}::row:{currentRowIndex}::{keyId}";
                if (!translations.TryGetValue(entryKey, out string? translated))
                {
                    continue;
                }

                doc.SetContent(targetNodeIdx, translated);
                updated++;
            }
        }

        return updated;
    }

    private static Dictionary<int, int> MapCryXmlBRowCells(CryXmlBinaryDocument doc, int rowIdx)
    {
        var map = new Dictionary<int, int>();
        int currentCol = 1;

        foreach (int cellIdx in doc.GetChildren(rowIdx))
        {
            if (!doc.GetTag(cellIdx).Equals("Cell", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (doc.TryGetAttribute(cellIdx, "ss:Index", out string? indexAttr) ||
                doc.TryGetAttribute(cellIdx, "Index", out indexAttr))
            {
                if (int.TryParse(indexAttr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int explicitCol) &&
                    explicitCol > 0)
                {
                    currentCol = explicitCol;
                }
            }

            int targetNode = cellIdx;
            foreach (int childIdx in doc.GetChildren(cellIdx))
            {
                if (doc.GetTag(childIdx).Equals("Data", StringComparison.OrdinalIgnoreCase))
                {
                    targetNode = childIdx;
                    break;
                }
            }

            map[currentCol] = targetNode;
            currentCol++;
        }

        return map;
    }

    // -------------------------------------------------------------------------
    // Plain-text XML extraction & injection (Workbook SpreadsheetML + Tables)
    // -------------------------------------------------------------------------

    private static void ExtractFromTextXml(
        string content,
        string keyPrefix,
        string archiveRelPath,
        List<PatchEntry> entries)
    {
        XDocument doc = LoadSafeXml(content);
        if (doc.Root is null)
        {
            return;
        }

        string rootName = doc.Root.Name.LocalName;
        if (rootName.Equals("Tables", StringComparison.OrdinalIgnoreCase))
        {
            ExtractTextXmlFlatTables(doc.Root, keyPrefix, archiveRelPath, entries);
        }
        else if (rootName.Equals("Workbook", StringComparison.OrdinalIgnoreCase))
        {
            ExtractTextXmlWorkbook(doc.Root, keyPrefix, archiveRelPath, entries);
        }
    }

    private static (int Updated, string? Content) InjectIntoTextXml(
        DetectedFileText detected,
        string keyPrefix,
        IReadOnlyDictionary<string, string> translations)
    {
        XDocument doc = LoadSafeXml(detected.Content);
        if (doc.Root is null)
        {
            return (0, null);
        }

        int updated = 0;
        string rootName = doc.Root.Name.LocalName;
        if (rootName.Equals("Tables", StringComparison.OrdinalIgnoreCase))
        {
            updated = InjectTextXmlFlatTables(doc.Root, keyPrefix, translations);
        }
        else if (rootName.Equals("Workbook", StringComparison.OrdinalIgnoreCase))
        {
            updated = InjectTextXmlWorkbook(doc.Root, keyPrefix, translations);
        }

        if (updated == 0)
        {
            return (0, null);
        }

        string body = doc.ToString(SaveOptions.DisableFormatting);
        string serialized = doc.Declaration is not null
            ? doc.Declaration.ToString() + detected.NewLine + body
            : body;

        serialized = PatchFileSystem.NormalizeNewLines(serialized, detected.NewLine);
        if (detected.Content.EndsWith('\n') && !serialized.EndsWith('\n'))
        {
            serialized += detected.NewLine;
        }

        return (updated, serialized);
    }

    private static void ExtractTextXmlFlatTables(
        XElement root,
        string keyPrefix,
        string archiveRelPath,
        List<PatchEntry> entries)
    {
        foreach (XElement table in root.Descendants().Where(e => e.Name.LocalName.Equals("Table", StringComparison.OrdinalIgnoreCase)))
        {
            int keyCol = -1;
            int origCol = -1;
            int transCol = -1;
            int rowIndex = 0;

            foreach (XElement row in table.Elements().Where(e => e.Name.LocalName.Equals("Row", StringComparison.OrdinalIgnoreCase)))
            {
                int currentRowIndex = rowIndex++;
                string content = row.Value;
                if (string.IsNullOrEmpty(content))
                {
                    continue;
                }

                string[] cols = content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                if (keyCol < 0)
                {
                    TryDetectFlatHeaderColumns(cols, out keyCol, out origCol, out transCol);
                    continue;
                }

                if (!TrySelectFlatRow(cols, keyCol, origCol, transCol, out string keyId, out int activeCol))
                {
                    continue;
                }

                string text = cols[activeCol];
                if (!IsTranslatableText(text))
                {
                    continue;
                }

                entries.Add(new PatchEntry($"{keyPrefix}::row:{currentRowIndex}::{keyId}", text, archiveRelPath));
            }
        }
    }

    private static int InjectTextXmlFlatTables(
        XElement root,
        string keyPrefix,
        IReadOnlyDictionary<string, string> translations)
    {
        int updated = 0;

        foreach (XElement table in root.Descendants().Where(e => e.Name.LocalName.Equals("Table", StringComparison.OrdinalIgnoreCase)))
        {
            int keyCol = -1;
            int origCol = -1;
            int transCol = -1;
            int rowIndex = 0;

            foreach (XElement row in table.Elements().Where(e => e.Name.LocalName.Equals("Row", StringComparison.OrdinalIgnoreCase)))
            {
                int currentRowIndex = rowIndex++;
                string content = row.Value;
                if (string.IsNullOrEmpty(content))
                {
                    continue;
                }

                string[] cols = content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                if (keyCol < 0)
                {
                    TryDetectFlatHeaderColumns(cols, out keyCol, out origCol, out transCol);
                    continue;
                }

                if (!TrySelectFlatRow(cols, keyCol, origCol, transCol, out string keyId, out int activeCol))
                {
                    continue;
                }

                if (!IsTranslatableText(cols[activeCol]))
                {
                    continue;
                }

                string entryKey = $"{keyPrefix}::row:{currentRowIndex}::{keyId}";
                if (!translations.TryGetValue(entryKey, out string? translated))
                {
                    continue;
                }

                cols[activeCol] = SanitizeFlatCellText(translated);
                SetElementValuePreservingCData(row, string.Join('\n', cols));
                updated++;
            }
        }

        return updated;
    }

    private static void ExtractTextXmlWorkbook(
        XElement root,
        string keyPrefix,
        string archiveRelPath,
        List<PatchEntry> entries)
    {
        foreach (XElement table in root.Descendants().Where(e => e.Name.LocalName.Equals("Table", StringComparison.OrdinalIgnoreCase)))
        {
            int keyCol = -1;
            int origCol = -1;
            int transCol = -1;
            int rowIndex = 0;

            foreach (XElement row in table.Elements().Where(e => e.Name.LocalName.Equals("Row", StringComparison.OrdinalIgnoreCase)))
            {
                int currentRowIndex = rowIndex++;
                Dictionary<int, XElement> colToTarget = MapTextXmlRowCells(row);
                if (colToTarget.Count == 0)
                {
                    continue;
                }

                if (keyCol < 0)
                {
                    TryDetectSpreadsheetHeaderColumns(
                        colToTarget,
                        el => el.Value,
                        out keyCol,
                        out origCol,
                        out transCol);
                    continue;
                }

                if (!TrySelectSpreadsheetTarget(
                        colToTarget,
                        el => el.Value,
                        keyCol,
                        origCol,
                        transCol,
                        out string keyId,
                        out _,
                        out string sourceText))
                {
                    continue;
                }

                entries.Add(new PatchEntry($"{keyPrefix}::row:{currentRowIndex}::{keyId}", sourceText, archiveRelPath));
            }
        }
    }

    private static int InjectTextXmlWorkbook(
        XElement root,
        string keyPrefix,
        IReadOnlyDictionary<string, string> translations)
    {
        int updated = 0;

        foreach (XElement table in root.Descendants().Where(e => e.Name.LocalName.Equals("Table", StringComparison.OrdinalIgnoreCase)))
        {
            int keyCol = -1;
            int origCol = -1;
            int transCol = -1;
            int rowIndex = 0;

            foreach (XElement row in table.Elements().Where(e => e.Name.LocalName.Equals("Row", StringComparison.OrdinalIgnoreCase)))
            {
                int currentRowIndex = rowIndex++;
                Dictionary<int, XElement> colToTarget = MapTextXmlRowCells(row);
                if (colToTarget.Count == 0)
                {
                    continue;
                }

                if (keyCol < 0)
                {
                    TryDetectSpreadsheetHeaderColumns(
                        colToTarget,
                        el => el.Value,
                        out keyCol,
                        out origCol,
                        out transCol);
                    continue;
                }

                if (!TrySelectSpreadsheetTarget(
                        colToTarget,
                        el => el.Value,
                        keyCol,
                        origCol,
                        transCol,
                        out string keyId,
                        out XElement? targetElement,
                        out _))
                {
                    continue;
                }

                string entryKey = $"{keyPrefix}::row:{currentRowIndex}::{keyId}";
                if (!translations.TryGetValue(entryKey, out string? translated) || targetElement is null)
                {
                    continue;
                }

                SetElementValuePreservingCData(targetElement, translated);
                updated++;
            }
        }

        return updated;
    }

    private static Dictionary<int, XElement> MapTextXmlRowCells(XElement row)
    {
        var map = new Dictionary<int, XElement>();
        int currentCol = 1;

        foreach (XElement cell in row.Elements().Where(e => e.Name.LocalName.Equals("Cell", StringComparison.OrdinalIgnoreCase)))
        {
            XAttribute? indexAttr = cell.Attributes()
                .FirstOrDefault(a => a.Name.LocalName.Equals("Index", StringComparison.OrdinalIgnoreCase));
            if (indexAttr is not null &&
                int.TryParse(indexAttr.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int explicitCol) &&
                explicitCol > 0)
            {
                currentCol = explicitCol;
            }

            XElement target = cell.Elements()
                .FirstOrDefault(e => e.Name.LocalName.Equals("Data", StringComparison.OrdinalIgnoreCase)) ?? cell;
            map[currentCol] = target;
            currentCol++;
        }

        return map;
    }

    private static XDocument LoadSafeXml(string content)
    {
        using var stringReader = new StringReader(content);
        using var xmlReader = XmlReader.Create(stringReader, SafeXmlReaderSettings);
        return XDocument.Load(xmlReader, LoadOptions.PreserveWhitespace);
    }

    private static void SetElementValuePreservingCData(XElement element, string value)
    {
        if (element.Nodes().OfType<XCData>().Any())
        {
            element.ReplaceNodes(new XCData(value));
        }
        else
        {
            element.Value = value;
        }
    }

    // -------------------------------------------------------------------------
    // Shared schema helpers
    // -------------------------------------------------------------------------

    private static bool TryDetectFlatHeaderColumns(string[] cols, out int keyCol, out int origCol, out int transCol)
    {
        keyCol = -1;
        origCol = -1;
        transCol = -1;

        for (int i = 0; i < cols.Length; i++)
        {
            string header = cols[i].Trim();
            if (keyCol < 0 && (header.Equals("AUDIO_FILENAME", StringComparison.OrdinalIgnoreCase) ||
                               header.Equals("KEY", StringComparison.OrdinalIgnoreCase)))
            {
                keyCol = i;
            }
            else if (origCol < 0 && header.Equals("ORIGINAL TEXT", StringComparison.OrdinalIgnoreCase))
            {
                origCol = i;
            }
            else if (transCol < 0 && header.Equals("TRANSLATED TEXT", StringComparison.OrdinalIgnoreCase))
            {
                transCol = i;
            }
        }

        if (keyCol >= 0 && (origCol >= 0 || transCol >= 0))
        {
            return true;
        }

        keyCol = -1;
        origCol = -1;
        transCol = -1;
        return false;
    }

    private static bool TrySelectFlatRow(
        string[] cols,
        int keyCol,
        int origCol,
        int transCol,
        out string keyId,
        out int activeCol)
    {
        keyId = string.Empty;
        activeCol = -1;

        if (keyCol < 0 || keyCol >= cols.Length)
        {
            return false;
        }

        string candidateKey = cols[keyCol].Trim();
        if (string.IsNullOrWhiteSpace(candidateKey))
        {
            return false;
        }

        if (transCol >= 0 && transCol < cols.Length && !string.IsNullOrWhiteSpace(cols[transCol]))
        {
            keyId = candidateKey;
            activeCol = transCol;
            return true;
        }

        if (origCol >= 0 && origCol < cols.Length && !string.IsNullOrWhiteSpace(cols[origCol]))
        {
            keyId = candidateKey;
            activeCol = origCol;
            return true;
        }

        return false;
    }

    private static bool TryDetectSpreadsheetHeaderColumns<TNode>(
        Dictionary<int, TNode> colToNode,
        Func<TNode, string> getText,
        out int keyCol,
        out int origCol,
        out int transCol)
    {
        keyCol = -1;
        origCol = -1;
        transCol = -1;

        foreach ((int col, TNode node) in colToNode)
        {
            string header = getText(node).Trim();
            if (keyCol < 0 && header.Equals("KEY", StringComparison.OrdinalIgnoreCase))
            {
                keyCol = col;
            }
            else if (origCol < 0 && header.Equals("ORIGINAL TEXT", StringComparison.OrdinalIgnoreCase))
            {
                origCol = col;
            }
            else if (transCol < 0 && header.Equals("TRANSLATED TEXT", StringComparison.OrdinalIgnoreCase))
            {
                transCol = col;
            }
        }

        if (keyCol > 0 && (origCol > 0 || transCol > 0))
        {
            return true;
        }

        keyCol = -1;
        origCol = -1;
        transCol = -1;
        return false;
    }

    private static bool TrySelectSpreadsheetTarget<TNode>(
        Dictionary<int, TNode> colToNode,
        Func<TNode, string> getText,
        int keyCol,
        int origCol,
        int transCol,
        out string keyId,
        out TNode targetNode,
        out string sourceText)
    {
        keyId = string.Empty;
        targetNode = default!;
        sourceText = string.Empty;

        if (!colToNode.TryGetValue(keyCol, out TNode? keyNode))
        {
            return false;
        }

        string candidateKey = getText(keyNode).Trim();
        if (string.IsNullOrWhiteSpace(candidateKey) || candidateKey.Equals("KEY", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (transCol > 0 && colToNode.TryGetValue(transCol, out TNode? transNode))
        {
            string transText = getText(transNode);
            if (!string.IsNullOrWhiteSpace(transText))
            {
                if (!IsTranslatableText(transText))
                {
                    return false;
                }

                keyId = candidateKey;
                targetNode = transNode;
                sourceText = transText;
                return true;
            }
        }

        if (origCol > 0 && colToNode.TryGetValue(origCol, out TNode? origNode))
        {
            string origText = getText(origNode);
            if (!string.IsNullOrWhiteSpace(origText))
            {
                if (!IsTranslatableText(origText))
                {
                    return false;
                }

                keyId = candidateKey;
                targetNode = origNode;
                sourceText = origText;
                return true;
            }
        }

        return false;
    }

    private static bool IsTranslatableText(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string trimmed = value.Trim();

        if (decimal.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
        {
            return false;
        }

        // Skip pure markup tags such as <CreditsLogo> or <header>
        if (trimmed.StartsWith('<') && trimmed.EndsWith('>') && trimmed.IndexOf('>') == trimmed.Length - 1)
        {
            return false;
        }

        // Skip @key_reference tokens without natural prose
        if (trimmed.StartsWith('@') && !trimmed.Any(char.IsWhiteSpace))
        {
            return false;
        }

        return trimmed.Any(char.IsLetter);
    }

    private static string SanitizeFlatCellText(string text) =>
        text.Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace('\r', ' ')
            .Replace('\n', ' ');

    private static bool IsTranslatableXmlEntry(string normalizedEntryPath)
    {
        if (!normalizedEntryPath.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string fileName = Path.GetFileName(normalizedEntryPath);
        if (fileName.Contains("do_not_translate", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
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

    private static bool IsArchiveOrParseException(Exception ex) =>
        ex is InvalidDataException or IOException or UnauthorizedAccessException or XmlException;

    private readonly record struct TargetArchive(string RelativePath, string FullPath);

    // -------------------------------------------------------------------------
    // CryEngine Binary XML (CryXmlB) reader / lossless writer
    // -------------------------------------------------------------------------

    private sealed class CryXmlBinaryDocument
    {
        private static readonly byte[] Magic = "CryXmlB\0"u8.ToArray();
        private const int HeaderSize = 44;
        private const int NodeSize = 28;
        private const int AttributeSize = 8;

        private readonly NodeRecord[] _nodes;
        private readonly AttributeRecord[] _attributes;
        private readonly int[] _children;

        private CryXmlBinaryDocument(NodeRecord[] nodes, AttributeRecord[] attributes, int[] children)
        {
            _nodes = nodes;
            _attributes = attributes;
            _children = children;
        }

        public int NodeCount => _nodes.Length;

        public static bool IsCryXmlB(ReadOnlySpan<byte> bytes) =>
            bytes.Length >= HeaderSize && bytes[..Magic.Length].SequenceEqual(Magic);

        public static CryXmlBinaryDocument Parse(byte[] bytes)
        {
            if (!IsCryXmlB(bytes))
            {
                throw new InvalidDataException("Not a valid CryXmlB binary XML stream.");
            }

            ReadOnlySpan<byte> span = bytes;
            int nodeOffset = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(12, 4));
            int nodeCount = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(16, 4));
            int attrOffset = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(20, 4));
            int attrCount = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(24, 4));
            int childOffset = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(28, 4));
            int childCount = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(32, 4));
            int stringOffset = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(36, 4));
            int stringSize = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(40, 4));

            if (nodeCount < 0 || attrCount < 0 || childCount < 0 || stringSize < 0 ||
                nodeOffset < HeaderSize || attrOffset < HeaderSize || childOffset < HeaderSize || stringOffset < HeaderSize ||
                (long)nodeOffset + (long)nodeCount * NodeSize > bytes.Length ||
                (long)attrOffset + (long)attrCount * AttributeSize > bytes.Length ||
                (long)childOffset + (long)childCount * 4 > bytes.Length ||
                (long)stringOffset + stringSize > bytes.Length)
            {
                throw new InvalidDataException("CryXmlB header offsets or counts are out of bounds.");
            }

            var nodes = new NodeRecord[nodeCount];
            for (int i = 0; i < nodeCount; i++)
            {
                int o = nodeOffset + i * NodeSize;
                int tagOff = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(o, 4));
                int contentOff = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(o + 4, 4));
                short nAttr = BinaryPrimitives.ReadInt16LittleEndian(span.Slice(o + 8, 2));
                short nChild = BinaryPrimitives.ReadInt16LittleEndian(span.Slice(o + 10, 2));
                int parent = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(o + 12, 4));
                int firstAttr = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(o + 16, 4));
                int firstChild = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(o + 20, 4));
                int reserved = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(o + 24, 4));

                nodes[i] = new NodeRecord
                {
                    Tag = ReadNullTerminatedUtf8(bytes, stringOffset, stringSize, tagOff),
                    Content = ReadNullTerminatedUtf8(bytes, stringOffset, stringSize, contentOff),
                    AttributeCount = nAttr,
                    ChildCount = nChild,
                    ParentIndex = parent,
                    FirstAttributeIndex = firstAttr,
                    FirstChildIndex = firstChild,
                    Reserved = reserved
                };
            }

            var attributes = new AttributeRecord[attrCount];
            for (int i = 0; i < attrCount; i++)
            {
                int o = attrOffset + i * AttributeSize;
                int keyOff = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(o, 4));
                int valOff = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(o + 4, 4));
                attributes[i] = new AttributeRecord(
                    ReadNullTerminatedUtf8(bytes, stringOffset, stringSize, keyOff),
                    ReadNullTerminatedUtf8(bytes, stringOffset, stringSize, valOff));
            }

            var children = new int[childCount];
            for (int i = 0; i < childCount; i++)
            {
                children[i] = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(childOffset + i * 4, 4));
            }

            return new CryXmlBinaryDocument(nodes, attributes, children);
        }

        public string GetTag(int nodeIndex) => _nodes[nodeIndex].Tag;

        public string GetContent(int nodeIndex) => _nodes[nodeIndex].Content;

        public void SetContent(int nodeIndex, string content) => _nodes[nodeIndex].Content = content;

        public IEnumerable<int> GetChildren(int nodeIndex)
        {
            NodeRecord node = _nodes[nodeIndex];
            int count = node.ChildCount;
            int first = node.FirstChildIndex;
            for (int i = 0; i < count; i++)
            {
                int idx = first + i;
                if ((uint)idx < (uint)_children.Length)
                {
                    int childNode = _children[idx];
                    if ((uint)childNode < (uint)_nodes.Length)
                    {
                        yield return childNode;
                    }
                }
            }
        }

        public bool TryGetAttribute(int nodeIndex, string name, out string? value)
        {
            NodeRecord node = _nodes[nodeIndex];
            int count = node.AttributeCount;
            int first = node.FirstAttributeIndex;
            for (int i = 0; i < count; i++)
            {
                int idx = first + i;
                if ((uint)idx < (uint)_attributes.Length &&
                    _attributes[idx].Key.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    value = _attributes[idx].Value;
                    return true;
                }
            }

            value = null;
            return false;
        }

        public byte[] Serialize()
        {
            var stringPool = new Dictionary<string, int>(StringComparer.Ordinal);
            using var stringStream = new MemoryStream();

            int Intern(string text)
            {
                if (stringPool.TryGetValue(text, out int existingOffset))
                {
                    return existingOffset;
                }

                int offset = (int)stringStream.Position;
                byte[] utf8 = Encoding.UTF8.GetBytes(text);
                stringStream.Write(utf8, 0, utf8.Length);
                stringStream.WriteByte(0);
                stringPool[text] = offset;
                return offset;
            }

            // Ensure empty string is at offset 0 (standard CryXmlB convention)
            Intern(string.Empty);

            var nodeTagOffsets = new int[_nodes.Length];
            var nodeContentOffsets = new int[_nodes.Length];
            for (int i = 0; i < _nodes.Length; i++)
            {
                nodeTagOffsets[i] = Intern(_nodes[i].Tag);
                nodeContentOffsets[i] = Intern(_nodes[i].Content);
            }

            var attrKeyOffsets = new int[_attributes.Length];
            var attrValOffsets = new int[_attributes.Length];
            for (int i = 0; i < _attributes.Length; i++)
            {
                attrKeyOffsets[i] = Intern(_attributes[i].Key);
                attrValOffsets[i] = Intern(_attributes[i].Value);
            }

            byte[] stringBytes = stringStream.ToArray();

            int nodeOffset = HeaderSize;
            int childOffset = nodeOffset + _nodes.Length * NodeSize;
            int attrOffset = childOffset + _children.Length * 4;
            int stringOffset = attrOffset + _attributes.Length * AttributeSize;
            int totalSize = stringOffset + stringBytes.Length;

            byte[] output = new byte[totalSize];
            Span<byte> span = output;

            Magic.CopyTo(span);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(8, 4), totalSize);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(12, 4), nodeOffset);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(16, 4), _nodes.Length);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(20, 4), attrOffset);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(24, 4), _attributes.Length);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(28, 4), childOffset);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(32, 4), _children.Length);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(36, 4), stringOffset);
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(40, 4), stringBytes.Length);

            for (int i = 0; i < _nodes.Length; i++)
            {
                int o = nodeOffset + i * NodeSize;
                NodeRecord n = _nodes[i];
                BinaryPrimitives.WriteInt32LittleEndian(span.Slice(o, 4), nodeTagOffsets[i]);
                BinaryPrimitives.WriteInt32LittleEndian(span.Slice(o + 4, 4), nodeContentOffsets[i]);
                BinaryPrimitives.WriteInt16LittleEndian(span.Slice(o + 8, 2), n.AttributeCount);
                BinaryPrimitives.WriteInt16LittleEndian(span.Slice(o + 10, 2), n.ChildCount);
                BinaryPrimitives.WriteInt32LittleEndian(span.Slice(o + 12, 4), n.ParentIndex);
                BinaryPrimitives.WriteInt32LittleEndian(span.Slice(o + 16, 4), n.FirstAttributeIndex);
                BinaryPrimitives.WriteInt32LittleEndian(span.Slice(o + 20, 4), n.FirstChildIndex);
                BinaryPrimitives.WriteInt32LittleEndian(span.Slice(o + 24, 4), n.Reserved);
            }

            for (int i = 0; i < _children.Length; i++)
            {
                BinaryPrimitives.WriteInt32LittleEndian(span.Slice(childOffset + i * 4, 4), _children[i]);
            }

            for (int i = 0; i < _attributes.Length; i++)
            {
                int o = attrOffset + i * AttributeSize;
                BinaryPrimitives.WriteInt32LittleEndian(span.Slice(o, 4), attrKeyOffsets[i]);
                BinaryPrimitives.WriteInt32LittleEndian(span.Slice(o + 4, 4), attrValOffsets[i]);
            }

            Buffer.BlockCopy(stringBytes, 0, output, stringOffset, stringBytes.Length);
            return output;
        }

        private static string ReadNullTerminatedUtf8(byte[] bytes, int stringOffset, int stringSize, int relOffset)
        {
            if (relOffset < 0 || relOffset >= stringSize)
            {
                throw new InvalidDataException($"CryXmlB string offset {relOffset} is out of bounds.");
            }

            int start = stringOffset + relOffset;
            int maxEnd = stringOffset + stringSize;
            int end = start;
            while (end < maxEnd && bytes[end] != 0)
            {
                end++;
            }

            return Encoding.UTF8.GetString(bytes, start, end - start);
        }

        private struct NodeRecord
        {
            public string Tag;
            public string Content;
            public short AttributeCount;
            public short ChildCount;
            public int ParentIndex;
            public int FirstAttributeIndex;
            public int FirstChildIndex;
            public int Reserved;
        }

        private readonly record struct AttributeRecord(string Key, string Value);
    }
}
