using VelcoTranslate.Core.Caching;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Text;
using VelcoTranslate.Core.Vision;
using Xunit;

namespace VelcoTranslate.Tests;

public class SubtitleOverlayEnhancementTests
{
    [Fact]
    public void ComputeLineAwareMaskBounds_HugsDetectedLines_AndDoesNotStretchToFullRoi()
    {
        var lines = new List<OcrBounds>
        {
            new(420, 60, 260, 26),
            new(450, 92, 200, 26)
        };
        var union = new OcrBounds(420, 60, 260, 58);

        var mask = SubtitleMaskSizer.ComputeLineAwareMaskBounds(
            lines,
            union,
            "Hello there, pilot.",
            "Merhaba oradaki, pilot.",
            roiWidthDip: 1200,
            roiHeightDip: 180,
            fontSize: 20.0,
            dpiScaleX: 1.0,
            dpiScaleY: 1.0);

        Assert.True(mask.Width < 400, $"Expected tight mask width, got {mask.Width}");
        Assert.True(mask.Width >= 260, $"Mask must cover original text width (260), got {mask.Width}");
        Assert.InRange(mask.X, 350, 450);
        Assert.InRange(mask.Y, 45, 70);
    }

    [Fact]
    public void EstimateGameFontSizeDip_MapsLineHeightAndSmoothsJitter()
    {
        var smallLines = new List<OcrBounds> { new(100, 20, 180, 20) };
        double smallFont = SubtitleFontScaler.EstimateGameFontSizeDip(smallLines, null, dpiScaleY: 1.0, fallbackFontSize: 23.0);
        Assert.InRange(smallFont, 14.5, 17.0);

        var largeLines = new List<OcrBounds> { new(100, 20, 300, 40) };
        double largeFont = SubtitleFontScaler.EstimateGameFontSizeDip(largeLines, null, dpiScaleY: 1.0, fallbackFontSize: 23.0);
        Assert.InRange(largeFont, 29.0, 33.0);

        // Smoothed transition from 16pt toward 31pt should move ~35% of the delta
        double smoothed = SubtitleFontScaler.EstimateGameFontSizeDip(largeLines, null, dpiScaleY: 1.0, fallbackFontSize: 23.0, previousSmoothedFontSize: smallFont);
        Assert.True(smoothed > smallFont && smoothed < largeFont);
    }

    [Fact]
    public void CalculateMicroFitFontSize_AdjustsGentlyForTranslationLengthRatio()
    {
        double shrunk = SubtitleFontScaler.CalculateMicroFitFontSize(24.0, originalLength: 20, translatedLength: 32, enabled: true);
        Assert.True(shrunk < 24.0 && shrunk >= 20.0);

        double grown = SubtitleFontScaler.CalculateMicroFitFontSize(20.0, originalLength: 40, translatedLength: 16, enabled: true);
        Assert.True(grown > 20.0 && grown <= 22.5);

        double disabled = SubtitleFontScaler.CalculateMicroFitFontSize(24.0, originalLength: 20, translatedLength: 40, enabled: false);
        Assert.Equal(24.0, disabled);
    }

    [Fact]
    public void AmbientMaskColorSampler_SamplesDarkenedPerimeterColor_AndHandlesDegenerateInputs()
    {
        const int w = 100;
        const int h = 60;
        byte[] bgra = new byte[w * h * 4];
        // Fill frame with muted steel-blue (B=120, G=80, R=40, A=255)
        for (int i = 0; i < bgra.Length; i += 4)
        {
            bgra[i] = 120;
            bgra[i + 1] = 80;
            bgra[i + 2] = 40;
            bgra[i + 3] = 255;
        }

        uint? sampled = AmbientMaskColorSampler.SampleAmbientMaskColorArgb(bgra, w, h, new OcrBounds(20, 15, 50, 20));
        Assert.NotNull(sampled);

        byte a = (byte)(sampled!.Value >> 24);
        byte r = (byte)(sampled.Value >> 16);
        byte g = (byte)(sampled.Value >> 8);
        byte b = (byte)sampled.Value;

        Assert.Equal(0xF2, a);
        Assert.True(b > g && g > r, "Darkened tint should preserve blue-dominant hue");
        Assert.True(b <= 64, "Mask luminance must stay dark for readable subtitles");

        Assert.Null(AmbientMaskColorSampler.SampleAmbientMaskColorArgb(bgra, w, h, null));
        Assert.Null(AmbientMaskColorSampler.SampleAmbientMaskColorArgb(Array.Empty<byte>(), w, h, new OcrBounds(0, 0, 10, 10)));
    }

    [Fact]
    public async Task GameProfile_NewOverlayDefaults_AndStorageRoundTripPreserveValues()
    {
        var tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "VelcoOverlayTest_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var storage = new ProfileStorageService(tempDir);
            var profile = new GameProfile
            {
                Id = "test-overlay",
                GameName = "TestGame",
                StylePreset = SubtitleStylePreset.NetflixClean,
                AutoMatchGameFontSize = false,
                MaskMicroFitEnabled = false,
                AdaptiveMaskColorEnabled = false,
                SmoothTransitionsEnabled = false,
                ShowCacheIndicator = true
            };

            Assert.True(await storage.SaveAsync(profile));
            var loaded = await storage.LoadAsync("test-overlay");
            Assert.NotNull(loaded);
            Assert.Equal(SubtitleStylePreset.NetflixClean, loaded!.StylePreset);
            Assert.False(loaded.AutoMatchGameFontSize);
            Assert.False(loaded.MaskMicroFitEnabled);
            Assert.False(loaded.AdaptiveMaskColorEnabled);
            Assert.False(loaded.SmoothTransitionsEnabled);
            Assert.True(loaded.ShowCacheIndicator);
        }
        finally
        {
            if (System.IO.Directory.Exists(tempDir))
            {
                System.IO.Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
