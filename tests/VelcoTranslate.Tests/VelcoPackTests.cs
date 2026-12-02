using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using VelcoTranslate.Core.Caching;
using VelcoTranslate.Core.Translation;
using Xunit;

namespace VelcoTranslate.Tests;

public class VelcoPackTests
{
    [Fact]
    public void VelcoPackService_RoundTripPreservesMetadataAndTurkishCharacters()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"vt_pack_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string srcCachePath = Path.Combine(tempDir, "src_cache.json");
        string dstCachePath = Path.Combine(tempDir, "dst_cache.json");
        string packPath = Path.Combine(tempDir, "test_game.velcopack");

        try
        {
            using var srcCache = new DiskCacheService(srcCachePath, TimeSpan.FromSeconds(10));
            srcCache.Set("Where is the flashlight?", "El feneri nerede? Şarjı bitmiş!");
            srcCache.Set("Press E to open", "Açmak için E tuşuna bas");

            var meta = VelcoPackService.ExportFromDiskCache(packPath, srcCache, "Outlast Test", "en", "tr", "Doğan");
            Assert.Equal(2, meta.EntryCount);
            Assert.True(File.Exists(packPath));

            using var dstCache = new DiskCacheService(dstCachePath, TimeSpan.FromSeconds(10));
            var (importedMeta, importedCount) = VelcoPackService.ImportIntoDiskCache(packPath, dstCache);

            Assert.Equal("Outlast Test", importedMeta.GameName);
            Assert.Equal("Doğan", importedMeta.Author);
            Assert.Equal(2, importedCount);
            Assert.True(dstCache.TryGet("Where is the flashlight?", out string? val));
            Assert.Equal("El feneri nerede? Şarjı bitmiş!", val);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void VelcoPackService_RejectsCorruptFile()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"vt_corrupt_{Guid.NewGuid():N}.velcopack");
        try
        {
            File.WriteAllText(tempFile, "not a gzip velcopack");
            Assert.Throws<InvalidDataException>(() => VelcoPackService.ImportFromFile(tempFile));
        }
        finally
        {
            if (File.Exists(tempFile))
                try { File.Delete(tempFile); } catch { }
        }
    }
}
