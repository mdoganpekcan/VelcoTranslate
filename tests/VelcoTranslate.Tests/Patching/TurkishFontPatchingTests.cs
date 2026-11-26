using System.Buffers.Binary;
using System.IO;
using VelcoTranslate.Core.Patching;
using VelcoTranslate.Core.Patching.Fonts;

namespace VelcoTranslate.Tests.Patching;

public sealed class TurkishFontPatchingTests : IDisposable
{
    private readonly string _tempDir;

    public TurkishFontPatchingTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "vt_font_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void TrueTypeGlyphInspector_DetectsMissingTurkishGlyphs_InAsciiOnlyFont()
    {
        byte[] asciiFont = BuildSyntheticTrueTypeFont(includeTurkishGlyphs: false);

        FontGlyphReport report = TrueTypeGlyphInspector.InspectBytes(asciiFont, "fonts/Roboto-Regular.ttf");

        Assert.True(report.IsReadable);
        Assert.False(report.SupportsAllTurkishGlyphs);
        Assert.Equal(12, report.MissingTurkishGlyphs.Count);
        Assert.Equal(FontStyleCategory.SansSerif, report.StyleCategory);
    }

    [Fact]
    public void TrueTypeGlyphInspector_AcceptsFontWithAllTurkishGlyphs()
    {
        byte[] turkishFont = BuildSyntheticTrueTypeFont(includeTurkishGlyphs: true);

        FontGlyphReport report = TrueTypeGlyphInspector.InspectBytes(turkishFont, "fonts/ConsolaMono.ttf");

        Assert.True(report.IsReadable);
        Assert.True(report.SupportsAllTurkishGlyphs);
        Assert.Empty(report.MissingTurkishGlyphs);
        Assert.Equal(FontStyleCategory.Monospace, report.StyleCategory);
    }

    [Fact]
    public void TrueTypeGlyphInspector_HandlesCorruptOrTruncatedDataGracefully()
    {
        FontGlyphReport emptyReport = TrueTypeGlyphInspector.InspectBytes(ReadOnlySpan<byte>.Empty, "fonts/empty.ttf");
        FontGlyphReport garbageReport = TrueTypeGlyphInspector.InspectBytes(new byte[] { 1, 2, 3, 4, 5, 6 }, "fonts/bad.ttf");

        byte[] valid = BuildSyntheticTrueTypeFont(includeTurkishGlyphs: true);
        byte[] truncated = valid[..24];
        FontGlyphReport truncatedReport = TrueTypeGlyphInspector.InspectBytes(truncated, "fonts/trunc.ttf");

        Assert.False(emptyReport.IsReadable);
        Assert.False(emptyReport.SupportsAllTurkishGlyphs);
        Assert.False(garbageReport.IsReadable);
        Assert.False(truncatedReport.IsReadable);
    }

    [Fact]
    public void GameFontInspector_ClassifiesVectorMissing_VectorReady_AndBitmapLegacy()
    {
        string missingDir = Path.Combine(_tempDir, "game_missing");
        Directory.CreateDirectory(Path.Combine(missingDir, "Data"));
        File.WriteAllBytes(Path.Combine(missingDir, "Data", "ui.ttf"), BuildSyntheticTrueTypeFont(includeTurkishGlyphs: false));

        var inspector = new GameFontInspector();
        GameFontAnalysis missingAnalysis = inspector.Inspect(missingDir);

        Assert.Equal(FontCompatibilityMode.VectorMissingTurkish, missingAnalysis.RecommendedMode);
        Assert.Equal(1, missingAnalysis.MissingTurkishFontCount);
        Assert.Single(missingAnalysis.VectorFonts);

        string readyDir = Path.Combine(_tempDir, "game_ready");
        Directory.CreateDirectory(Path.Combine(readyDir, "Data"));
        File.WriteAllBytes(Path.Combine(readyDir, "Data", "ui.ttf"), BuildSyntheticTrueTypeFont(includeTurkishGlyphs: true));

        GameFontAnalysis readyAnalysis = inspector.Inspect(readyDir);

        Assert.Equal(FontCompatibilityMode.VectorTurkishReady, readyAnalysis.RecommendedMode);
        Assert.Equal(0, readyAnalysis.MissingTurkishFontCount);

        string bitmapDir = Path.Combine(_tempDir, "game_bitmap");
        Directory.CreateDirectory(Path.Combine(bitmapDir, "fonts"));
        File.WriteAllText(Path.Combine(bitmapDir, "fonts", "hud.fnt"), "info face=\"Arial\"");

        GameFontAnalysis bitmapAnalysis = inspector.Inspect(bitmapDir);

        Assert.Equal(FontCompatibilityMode.BitmapLegacyAsciiRecommended, bitmapAnalysis.RecommendedMode);
        Assert.Equal(1, bitmapAnalysis.BitmapFontCount);

        string frozenbyteDir = Path.Combine(_tempDir, "game_frozenbyte");
        Directory.CreateDirectory(frozenbyteDir);

        GameFontAnalysis engineAnalysis = inspector.Inspect(frozenbyteDir, "Frozenbyte (Shadowgrounds)");

        Assert.Equal(FontCompatibilityMode.BitmapLegacyAsciiRecommended, engineAnalysis.RecommendedMode);
    }

    [Fact]
    public void GameFontPatcher_BacksUpOriginalFont_ReplacesWithTurkishFont_AndRestoresExactOriginalBytes()
    {
        string gameDir = Path.Combine(_tempDir, "game_patch");
        string fontSubDir = Path.Combine(gameDir, "Assets", "Fonts");
        Directory.CreateDirectory(fontSubDir);

        byte[] originalAsciiFont = BuildSyntheticTrueTypeFont(includeTurkishGlyphs: false);
        string targetFontPath = Path.Combine(fontSubDir, "Dialog.ttf");
        File.WriteAllBytes(targetFontPath, originalAsciiFont);

        string replacementFontPath = Path.Combine(_tempDir, "SystemTurkish.ttf");
        byte[] turkishReplacementFont = BuildSyntheticTrueTypeFont(includeTurkishGlyphs: true);
        File.WriteAllBytes(replacementFontPath, turkishReplacementFont);

        var inspector = new GameFontInspector();
        GameFontAnalysis initialAnalysis = inspector.Inspect(gameDir);
        Assert.Equal(FontCompatibilityMode.VectorMissingTurkish, initialAnalysis.RecommendedMode);

        var backupManager = new BackupManager();
        var patcher = new GameFontPatcher(backupManager, _ => replacementFontPath);

        FontPatchResult patchResult = patcher.PatchMissingTurkishFonts(gameDir, initialAnalysis.VectorFonts);

        Assert.Equal(1, patchResult.PatchedCount);
        Assert.Equal(0, patchResult.SkippedCount);
        Assert.Contains("Assets/Fonts/Dialog.ttf", patchResult.PatchedFiles);
        Assert.True(backupManager.HasActiveBackup(gameDir));

        FontGlyphReport patchedReport = TrueTypeGlyphInspector.InspectFile(targetFontPath, "Assets/Fonts/Dialog.ttf");
        Assert.True(patchedReport.IsReadable);
        Assert.True(patchedReport.SupportsAllTurkishGlyphs);

        RestoreResult restoreResult = backupManager.RestoreAll(gameDir);
        Assert.True(restoreResult.Success);
        Assert.Equal(1, restoreResult.RestoredCount);

        byte[] restoredBytes = File.ReadAllBytes(targetFontPath);
        Assert.Equal(originalAsciiFont, restoredBytes);
    }

    private static byte[] BuildSyntheticTrueTypeFont(bool includeTurkishGlyphs)
    {
        var segments = new List<(ushort Start, ushort End, short Delta)>
        {
            (0x0020, 0x007E, 1)
        };

        if (includeTurkishGlyphs)
        {
            ushort[] turkishCodePoints =
            [
                0x00C7, 0x00D6, 0x00DC, 0x00E7, 0x00F6, 0x00FC,
                0x011E, 0x011F, 0x0130, 0x0131, 0x015E, 0x015F
            ];

            ushort nextGlyphId = 200;
            foreach (ushort cp in turkishCodePoints)
            {
                short delta = unchecked((short)(nextGlyphId - cp));
                segments.Add((cp, cp, delta));
                nextGlyphId++;
            }
        }

        // Mandatory sentinel segment at 0xFFFF
        segments.Add((0xFFFF, 0xFFFF, 1));

        byte[] cmapTable = BuildFormat4Cmap(segments);
        byte[] headTable = new byte[54];
        BinaryPrimitives.WriteUInt32BigEndian(headTable.AsSpan(0, 4), 0x00010000); // version 1.0
        BinaryPrimitives.WriteUInt32BigEndian(headTable.AsSpan(12, 4), 0x5F0F3CF5); // magicNumber

        const int headerSize = 12;
        const int tableRecordSize = 16;
        const int numTables = 2;
        int cmapOffset = headerSize + numTables * tableRecordSize;
        int cmapPaddedLength = (cmapTable.Length + 3) & ~3;
        int headOffset = cmapOffset + cmapPaddedLength;
        int headPaddedLength = (headTable.Length + 3) & ~3;

        byte[] sfnt = new byte[headOffset + headPaddedLength];
        Span<byte> span = sfnt;

        // SFNT offset table
        BinaryPrimitives.WriteUInt32BigEndian(span.Slice(0, 4), 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(4, 2), numTables);
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(6, 2), 32);
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(8, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(10, 2), 0);

        // Table record 0: "cmap"
        WriteTableRecord(span.Slice(12, 16), 0x636D6170, (uint)cmapOffset, (uint)cmapTable.Length);
        // Table record 1: "head"
        WriteTableRecord(span.Slice(28, 16), 0x68656164, (uint)headOffset, (uint)headTable.Length);

        cmapTable.CopyTo(span.Slice(cmapOffset, cmapTable.Length));
        headTable.CopyTo(span.Slice(headOffset, headTable.Length));

        return sfnt;
    }

    private static void WriteTableRecord(Span<byte> record, uint tag, uint offset, uint length)
    {
        BinaryPrimitives.WriteUInt32BigEndian(record.Slice(0, 4), tag);
        BinaryPrimitives.WriteUInt32BigEndian(record.Slice(4, 4), 0); // checksum
        BinaryPrimitives.WriteUInt32BigEndian(record.Slice(8, 4), offset);
        BinaryPrimitives.WriteUInt32BigEndian(record.Slice(12, 4), length);
    }

    private static byte[] BuildFormat4Cmap(IReadOnlyList<(ushort Start, ushort End, short Delta)> segments)
    {
        int segCount = segments.Count;
        ushort segCountX2 = (ushort)(segCount * 2);
        int subtableLength = 16 + segCount * 8;
        int cmapLength = 4 + 8 + subtableLength;

        byte[] cmap = new byte[cmapLength];
        Span<byte> span = cmap;

        // cmap header: version=0, numTables=1
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(0, 2), 0);
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(2, 2), 1);

        // encoding record: platformID=3 (Windows), encodingID=1 (Unicode BMP), offset=12
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(4, 2), 3);
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(6, 2), 1);
        BinaryPrimitives.WriteUInt32BigEndian(span.Slice(8, 4), 12);

        // Format 4 subtable at offset 12
        Span<byte> sub = span.Slice(12);
        BinaryPrimitives.WriteUInt16BigEndian(sub.Slice(0, 2), 4);
        BinaryPrimitives.WriteUInt16BigEndian(sub.Slice(2, 2), (ushort)subtableLength);
        BinaryPrimitives.WriteUInt16BigEndian(sub.Slice(4, 2), 0);
        BinaryPrimitives.WriteUInt16BigEndian(sub.Slice(6, 2), segCountX2);
        BinaryPrimitives.WriteUInt16BigEndian(sub.Slice(8, 2), 0);
        BinaryPrimitives.WriteUInt16BigEndian(sub.Slice(10, 2), 0);
        BinaryPrimitives.WriteUInt16BigEndian(sub.Slice(12, 2), 0);

        int endCodeBase = 14;
        int startCodeBase = 16 + 2 * segCount;
        int idDeltaBase = 16 + 4 * segCount;
        int idRangeOffsetBase = 16 + 6 * segCount;

        for (int i = 0; i < segCount; i++)
        {
            var (start, end, delta) = segments[i];
            BinaryPrimitives.WriteUInt16BigEndian(sub.Slice(endCodeBase + i * 2, 2), end);
            BinaryPrimitives.WriteUInt16BigEndian(sub.Slice(startCodeBase + i * 2, 2), start);
            BinaryPrimitives.WriteUInt16BigEndian(sub.Slice(idDeltaBase + i * 2, 2), unchecked((ushort)delta));
            BinaryPrimitives.WriteUInt16BigEndian(sub.Slice(idRangeOffsetBase + i * 2, 2), 0);
        }

        return cmap;
    }
}
