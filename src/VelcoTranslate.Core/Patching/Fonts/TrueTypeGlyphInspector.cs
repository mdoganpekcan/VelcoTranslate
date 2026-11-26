using System.Buffers.Binary;

namespace VelcoTranslate.Core.Patching.Fonts;

/// <summary>
/// Pure C# SFNT (.ttf / .otf / .ttc) binary inspector that checks whether a font
/// contains glyph mappings for all 12 Turkish characters.
/// </summary>
public static class TrueTypeGlyphInspector
{
    private const uint SfntTrueTypeVersion = 0x00010000;
    private const uint SfntOpenTypeCffTag = 0x4F54544F; // "OTTO"
    private const uint SfntCollectionTag = 0x74746366;  // "ttcf"
    private const uint CmapTableTag = 0x636D6170;       // "cmap"

    private const int SfntHeaderSize = 12;
    private const int TableRecordSize = 16;
    private const int TtcHeaderMinSize = 16;

    private static readonly char[] TurkishCharacters =
    [
        'ğ', 'Ğ', 'ş', 'Ş', 'ı', 'İ', 'ö', 'Ö', 'ü', 'Ü', 'ç', 'Ç'
    ];

    public static FontGlyphReport InspectFile(string fullPath, string relativePath)
    {
        FontStyleCategory style = DetectStyleCategory(relativePath);
        if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
        {
            return Unreadable(relativePath, style);
        }

        try
        {
            byte[] data = File.ReadAllBytes(fullPath);
            return InspectBytes(data, relativePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Unreadable(relativePath, style);
        }
    }

    public static FontGlyphReport InspectBytes(ReadOnlySpan<byte> data, string relativePath)
    {
        FontStyleCategory style = DetectStyleCategory(relativePath);

        if (data.Length < SfntHeaderSize)
        {
            return Unreadable(relativePath, style);
        }

        int sfntOffset = 0;
        uint version = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(0, 4));

        if (version == SfntCollectionTag)
        {
            if (data.Length < TtcHeaderMinSize)
            {
                return Unreadable(relativePath, style);
            }

            uint numFonts = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(8, 4));
            if (numFonts == 0)
            {
                return Unreadable(relativePath, style);
            }

            uint firstFontOffset = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(12, 4));
            if (firstFontOffset > int.MaxValue || (long)firstFontOffset + SfntHeaderSize > data.Length)
            {
                return Unreadable(relativePath, style);
            }

            sfntOffset = (int)firstFontOffset;
            version = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(sfntOffset, 4));
        }

        if (version is not (SfntTrueTypeVersion or SfntOpenTypeCffTag))
        {
            return Unreadable(relativePath, style);
        }

        if (!TryGetTableSpan(data, sfntOffset, CmapTableTag, out ReadOnlySpan<byte> cmapSpan))
        {
            return Unreadable(relativePath, style);
        }

        if (!TryFindBestCmapSubtable(cmapSpan, out ReadOnlySpan<byte> subtable, out ushort format))
        {
            return Unreadable(relativePath, style);
        }

        var missing = new List<char>(TurkishCharacters.Length);
        foreach (char ch in TurkishCharacters)
        {
            bool mapped = format switch
            {
                4 => IsMappedFormat4(subtable, ch),
                12 => IsMappedFormat12(subtable, ch),
                _ => false
            };

            if (!mapped)
            {
                missing.Add(ch);
            }
        }

        return new FontGlyphReport(
            RelativePath: relativePath,
            IsReadable: true,
            SupportsAllTurkishGlyphs: missing.Count == 0,
            MissingTurkishGlyphs: missing,
            StyleCategory: style);
    }

    internal static FontStyleCategory DetectStyleCategory(string relativePath)
    {
        string fileName = Path.GetFileName(relativePath ?? string.Empty).ToLowerInvariant();

        if (fileName.Contains("mono", StringComparison.Ordinal) ||
            fileName.Contains("console", StringComparison.Ordinal) ||
            fileName.Contains("consola", StringComparison.Ordinal) ||
            fileName.Contains("courier", StringComparison.Ordinal) ||
            fileName.Contains("code", StringComparison.Ordinal) ||
            fileName.Contains("fixed", StringComparison.Ordinal))
        {
            return FontStyleCategory.Monospace;
        }

        if (fileName.Contains("serif", StringComparison.Ordinal) ||
            fileName.Contains("times", StringComparison.Ordinal) ||
            fileName.Contains("georgia", StringComparison.Ordinal) ||
            fileName.Contains("roman", StringComparison.Ordinal) ||
            fileName.Contains("garamond", StringComparison.Ordinal) ||
            fileName.Contains("cinzel", StringComparison.Ordinal) ||
            fileName.Contains("palatino", StringComparison.Ordinal))
        {
            return FontStyleCategory.Serif;
        }

        if (fileName.Contains("bold", StringComparison.Ordinal) ||
            fileName.Contains("black", StringComparison.Ordinal) ||
            fileName.Contains("heavy", StringComparison.Ordinal) ||
            fileName.Contains("bd.", StringComparison.Ordinal))
        {
            return FontStyleCategory.BoldSans;
        }

        return FontStyleCategory.SansSerif;
    }

    private static FontGlyphReport Unreadable(string relativePath, FontStyleCategory style) =>
        new(relativePath, IsReadable: false, SupportsAllTurkishGlyphs: false, Array.Empty<char>(), style);

    private static bool TryGetTableSpan(
        ReadOnlySpan<byte> data,
        int sfntOffset,
        uint targetTag,
        out ReadOnlySpan<byte> tableSpan)
    {
        tableSpan = default;
        if (sfntOffset + SfntHeaderSize > data.Length)
        {
            return false;
        }

        ushort numTables = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(sfntOffset + 4, 2));
        long directoryEnd = sfntOffset + SfntHeaderSize + (long)numTables * TableRecordSize;
        if (directoryEnd > data.Length)
        {
            return false;
        }

        for (int i = 0; i < numTables; i++)
        {
            int recordOffset = sfntOffset + SfntHeaderSize + i * TableRecordSize;
            uint tag = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(recordOffset, 4));
            if (tag != targetTag)
            {
                continue;
            }

            uint offset = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(recordOffset + 8, 4));
            uint length = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(recordOffset + 12, 4));
            if (offset > int.MaxValue || length > int.MaxValue || (long)offset + length > data.Length)
            {
                return false;
            }

            tableSpan = data.Slice((int)offset, (int)length);
            return true;
        }

        return false;
    }

    private static bool TryFindBestCmapSubtable(
        ReadOnlySpan<byte> cmapSpan,
        out ReadOnlySpan<byte> bestSubtable,
        out ushort bestFormat)
    {
        bestSubtable = default;
        bestFormat = 0;

        if (cmapSpan.Length < 4)
        {
            return false;
        }

        ushort numTables = BinaryPrimitives.ReadUInt16BigEndian(cmapSpan.Slice(2, 2));
        if (4 + (long)numTables * 8 > cmapSpan.Length)
        {
            return false;
        }

        int bestPriority = int.MaxValue;

        for (int i = 0; i < numTables; i++)
        {
            int recordOffset = 4 + i * 8;
            ushort platformId = BinaryPrimitives.ReadUInt16BigEndian(cmapSpan.Slice(recordOffset, 2));
            ushort encodingId = BinaryPrimitives.ReadUInt16BigEndian(cmapSpan.Slice(recordOffset + 2, 2));
            uint subtableOffset = BinaryPrimitives.ReadUInt32BigEndian(cmapSpan.Slice(recordOffset + 4, 4));

            int priority = GetEncodingPriority(platformId, encodingId);
            if (priority >= bestPriority)
            {
                continue;
            }

            if (subtableOffset > int.MaxValue || (int)subtableOffset + 4 > cmapSpan.Length)
            {
                continue;
            }

            ReadOnlySpan<byte> candidate = cmapSpan.Slice((int)subtableOffset);
            ushort format = BinaryPrimitives.ReadUInt16BigEndian(candidate.Slice(0, 2));

            if (format == 4 && IsValidFormat4Header(candidate) ||
                format == 12 && IsValidFormat12Header(candidate))
            {
                bestPriority = priority;
                bestSubtable = candidate;
                bestFormat = format;
            }
        }

        return bestPriority != int.MaxValue;
    }

    private static int GetEncodingPriority(ushort platformId, ushort encodingId) =>
        (platformId, encodingId) switch
        {
            (3, 10) => 0,
            (0, 4) => 1,
            (3, 1) => 2,
            (0, 3) => 3,
            (0, 0) => 4,
            _ => int.MaxValue
        };

    private static bool IsValidFormat4Header(ReadOnlySpan<byte> sub)
    {
        if (sub.Length < 14)
        {
            return false;
        }

        ushort length = BinaryPrimitives.ReadUInt16BigEndian(sub.Slice(2, 2));
        ushort segCountX2 = BinaryPrimitives.ReadUInt16BigEndian(sub.Slice(6, 2));
        if (length < 14 || length > sub.Length || segCountX2 < 2 || (segCountX2 & 1) != 0)
        {
            return false;
        }

        int segCount = segCountX2 / 2;
        return 16 + segCount * 8 <= length;
    }

    private static bool IsValidFormat12Header(ReadOnlySpan<byte> sub)
    {
        if (sub.Length < 16)
        {
            return false;
        }

        uint length = BinaryPrimitives.ReadUInt32BigEndian(sub.Slice(4, 4));
        uint numGroups = BinaryPrimitives.ReadUInt32BigEndian(sub.Slice(12, 4));
        if (length < 16 || length > sub.Length)
        {
            return false;
        }

        return 16 + (long)numGroups * 12 <= length;
    }

    private static bool IsMappedFormat4(ReadOnlySpan<byte> sub, ushort codePoint)
    {
        ushort segCountX2 = BinaryPrimitives.ReadUInt16BigEndian(sub.Slice(6, 2));
        int segCount = segCountX2 / 2;

        const int endCodeBase = 14;
        int startCodeBase = 16 + 2 * segCount;
        int idDeltaBase = 16 + 4 * segCount;
        int idRangeOffsetBase = 16 + 6 * segCount;

        for (int i = 0; i < segCount; i++)
        {
            ushort endCode = BinaryPrimitives.ReadUInt16BigEndian(sub.Slice(endCodeBase + i * 2, 2));
            if (codePoint > endCode)
            {
                continue;
            }

            ushort startCode = BinaryPrimitives.ReadUInt16BigEndian(sub.Slice(startCodeBase + i * 2, 2));
            if (codePoint < startCode)
            {
                return false;
            }

            short idDelta = (short)BinaryPrimitives.ReadUInt16BigEndian(sub.Slice(idDeltaBase + i * 2, 2));
            int idRangeOffsetPos = idRangeOffsetBase + i * 2;
            ushort idRangeOffset = BinaryPrimitives.ReadUInt16BigEndian(sub.Slice(idRangeOffsetPos, 2));

            if (idRangeOffset == 0)
            {
                int glyphId = (codePoint + idDelta) & 0xFFFF;
                return glyphId != 0;
            }

            int glyphIdOffset = idRangeOffsetPos + idRangeOffset + 2 * (codePoint - startCode);
            if (glyphIdOffset < 0 || glyphIdOffset + 2 > sub.Length)
            {
                return false;
            }

            ushort rawGlyphId = BinaryPrimitives.ReadUInt16BigEndian(sub.Slice(glyphIdOffset, 2));
            if (rawGlyphId == 0)
            {
                return false;
            }

            int mappedGlyphId = (rawGlyphId + idDelta) & 0xFFFF;
            return mappedGlyphId != 0;
        }

        return false;
    }

    private static bool IsMappedFormat12(ReadOnlySpan<byte> sub, uint codePoint)
    {
        uint numGroups = BinaryPrimitives.ReadUInt32BigEndian(sub.Slice(12, 4));
        for (uint i = 0; i < numGroups; i++)
        {
            int groupOffset = 16 + (int)(i * 12);
            uint startCharCode = BinaryPrimitives.ReadUInt32BigEndian(sub.Slice(groupOffset, 4));
            uint endCharCode = BinaryPrimitives.ReadUInt32BigEndian(sub.Slice(groupOffset + 4, 4));

            if (codePoint >= startCharCode && codePoint <= endCharCode)
            {
                uint startGlyphId = BinaryPrimitives.ReadUInt32BigEndian(sub.Slice(groupOffset + 8, 4));
                uint glyphId = startGlyphId + (codePoint - startCharCode);
                return glyphId != 0;
            }
        }

        return false;
    }
}
