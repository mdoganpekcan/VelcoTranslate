using System;
using System.IO;
using System.Threading.Tasks;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Vision;
using Xunit;

namespace VelcoTranslate.Tests;

public class RapidOcrEngineTests
{
    [Fact]
    public void RapidOcrEngine_FallsBackToWinRt_WhenModelsMissing()
    {
        // Boş bir model dizini verildiğinde model dosyaları bulunamaz,
        // IsAvailable = false kalır ve WinRT fallback'e geçiş yapılır; çökme yok.
        var emptyDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(emptyDir);

        try
        {
            using var engine = new RapidOcrEngine(emptyDir, "Cpu");

            Assert.False(engine.IsAvailable);
            Assert.Equal("WinRT OCR (Fallback)", engine.ActiveEngineName);

            // Çökmeden dönmelidir (fallback geçerli olduğu için burada WinRT çalışır,
            // ancak win32 OCR motoru mevcut olmayabilir; metin boş olabilir ama exception fırlatılmamalı).
            var result = engine.RecognizeFromBgra32Async(Array.Empty<byte>(), 0, 0).GetAwaiter().GetResult();
            Assert.Null(result);
        }
        finally
        {
            Directory.Delete(emptyDir, true);
        }
    }

    [Fact]
    public void RapidOcrEngine_Dispose_IsIdempotent()
    {
        var emptyDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(emptyDir);

        try
        {
            using var engine = new RapidOcrEngine(emptyDir, "Cpu");

            // IDisposable iki kez çağrılabilir; hata fırlatılmamalı.
            engine.Dispose();
            engine.Dispose();
        }
        finally
        {
            Directory.Delete(emptyDir, true);
        }
    }

    [Fact]
    public async Task RapidOcrEngine_NullOrEmptyPixels_ReturnsEmptyWithoutThrowing()
    {
        var emptyDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(emptyDir);

        try
        {
            using var engine = new RapidOcrEngine(emptyDir, "Cpu");

            // null
            var r1 = await engine.RecognizeWithBoundsFromBgra32Async(null!, 0, 0);
            Assert.Equal(string.Empty, r1.Text);
            Assert.Null(r1.Bounds);

            // empty array
            var r2 = await engine.RecognizeWithBoundsFromBgra32Async(Array.Empty<byte>(), 10, 10);
            Assert.Equal(string.Empty, r2.Text);
            Assert.Null(r2.Bounds);

            // valid size but empty content
            var r3 = await engine.RecognizeFromBgra32Async(new byte[0], 0, 0);
            Assert.Null(r3);

            // preprocess preset Raw with null/empty
            engine.PreprocessPreset = OcrPreprocessPreset.Raw;
            var r4 = await engine.RecognizeWithBoundsFromBgra32Async(null!, 0, 0);
            Assert.Equal(string.Empty, r4.Text);
        }
        finally
        {
            Directory.Delete(emptyDir, true);
        }
    }
}
