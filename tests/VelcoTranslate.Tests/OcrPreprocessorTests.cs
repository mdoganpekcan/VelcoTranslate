using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Vision;
using Xunit;

namespace VelcoTranslate.Tests;

public class OcrPreprocessorTests
{
    [Fact]
    public void LuminanceFilter_UseMaxChannel_PreservesCyanRetroPixels_WhileDefaultStaysUnchanged()
    {
        // BGRA: B=197, G=168, R=123 (cyan retro text), threshold 160
        byte[] bgra = { 197, 168, 123, 255 };
        byte[] maskDefault = new byte[1];
        byte[] maskMax = new byte[1];

        // Default BT.601 luma = (123*77 + 168*150 + 197*29) >> 8 = 40384 >> 8 = 157 < 160 => 0
        LuminanceFilter.ApplyThresholdBgra32(bgra, maskDefault, luminanceThreshold: 160);
        Assert.Equal(0, maskDefault[0]);

        // useMaxChannel = Math.Max(123, 168, 197) = 197 >= 160 => 255
        LuminanceFilter.ApplyThresholdBgra32(bgra, maskMax, luminanceThreshold: 160, useMaxChannel: true);
        Assert.Equal(255, maskMax[0]);
    }

    [Fact]
    public void PrepareForOcr_RetroWideColored_AppliesAnisotropicScalingAndWhitePadding()
    {
        // 400x80 solid mid-gray
        byte[] bgra = new byte[400 * 80 * 4];
        for (int i = 0; i < bgra.Length; i += 4)
        {
            bgra[i] = 128; bgra[i + 1] = 128; bgra[i + 2] = 128; bgra[i + 3] = 255;
        }

        byte[] outImg = OcrImagePreprocessor.PrepareForOcr(
            bgra, 400, 80, OcrPreprocessPreset.RetroWideColored,
            out int outW, out int outH, out double scaleX, out double scaleY, out int padPx);

        Assert.Equal(1.95, scaleX, 1e-6);
        Assert.Equal(3.0, scaleY, 1e-6);
        Assert.Equal(16, padPx);
        // Pure white border pixels (#FFFFFF)
        Assert.Equal(255, outImg[0]);
        Assert.Equal(255, outImg[1]);
        Assert.Equal(255, outImg[2]);
    }

    [Fact]
    public void PrepareForOcr_RetroWideColored_InvertsCyanOnBlackToDarkOnWhite()
    {
        // 10x10: black background with a single cyan pixel at center
        byte[] bgra = new byte[10 * 10 * 4];
        for (int i = 0; i < bgra.Length; i += 4)
        {
            bgra[i] = 0; bgra[i + 1] = 0; bgra[i + 2] = 0; bgra[i + 3] = 255;
        }
        int cx = 5, cy = 5;
        int o = (cy * 10 + cx) * 4;
        bgra[o] = 197; bgra[o + 1] = 168; bgra[o + 2] = 123; bgra[o + 3] = 255;

        byte[] outImg = OcrImagePreprocessor.PrepareForOcr(
            bgra, 10, 10, OcrPreprocessPreset.RetroWideColored,
            out int outW, out int outH, out double scaleX, out double scaleY, out int padPx);

        // Padding area is pure white (#FFFFFF)
        int bgIdx = (padPx * outW + padPx) * 4;
        Assert.Equal(255, outImg[bgIdx]);
        Assert.Equal(255, outImg[bgIdx + 1]);
        Assert.Equal(255, outImg[bgIdx + 2]);

        // Dark ink (#101010) present somewhere => cyan inverted to dark-on-white
        bool hasDark = false;
        for (int i = 0; i < outImg.Length; i += 4)
        {
            if (outImg[i] < 40 && outImg[i + 1] < 40 && outImg[i + 2] < 40)
            {
                hasDark = true;
                break;
            }
        }
        Assert.True(hasDark);
    }

    [Fact]
    public void PrepareForOcr_WhiteTextHsv_IsolatesWhiteTextFromColoredBackground()
    {
        // Red background (B=0,G=0,R=255) with a white pixel at center
        byte[] bgra = new byte[20 * 20 * 4];
        for (int i = 0; i < bgra.Length; i += 4)
        {
            bgra[i] = 0; bgra[i + 1] = 0; bgra[i + 2] = 255; bgra[i + 3] = 255;
        }
        int o = (10 * 20 + 10) * 4;
        bgra[o] = 255; bgra[o + 1] = 255; bgra[o + 2] = 255; bgra[o + 3] = 255;

        byte[] outImg = OcrImagePreprocessor.PrepareForOcr(
            bgra, 20, 20, OcrPreprocessPreset.WhiteTextHsv,
            out int outW, out int outH, out double scaleX, out double scaleY, out int padPx);

        Assert.Equal(2.0, scaleX);
        Assert.Equal(2.0, scaleY);
        Assert.Equal(16, padPx);

        // Dark ink (#101010) present => white text isolated
        bool hasDark = false;
        for (int i = 0; i < outImg.Length; i += 4)
        {
            if (outImg[i] < 40 && outImg[i + 1] < 40 && outImg[i + 2] < 40)
            {
                hasDark = true;
                break;
            }
        }
        Assert.True(hasDark);
    }

    [Fact]
    public void MapBoundsBackToOriginalRoi_Anisotropic_MapsAccurately()
    {
        // Preprocessed bounds in a 780x240 image (400x80 scaled 1.95x / 3.0x + 16 padding)
        var preprocessed = new OcrBounds(16 + 100 * 1.95, 16 + 20 * 3.0, 50 * 1.95, 10 * 3.0);
        var mapped = OcrImagePreprocessor.MapBoundsBackToOriginalRoi(
            preprocessed, 1.95, 3.0, 16, 400, 80);

        Assert.NotNull(mapped);
        Assert.Equal(100, mapped.X, 1e-6);
        Assert.Equal(20, mapped.Y, 1e-6);
        Assert.Equal(50, mapped.Width, 1e-6);
        Assert.Equal(10, mapped.Height, 1e-6);
    }
}
