using VelcoTranslate.Core.Vision;
using Xunit;

namespace VelcoTranslate.Tests;

public class VisionAndFilterTests
{
    [Fact]
    public void LuminanceFilter_BrightWhite_PassesThreshold()
    {
        // 1 pixel BGRA: White (255, 255, 255, 255)
        byte[] bgra = { 255, 255, 255, 255 };
        byte[] mask = new byte[1];

        LuminanceFilter.ApplyThresholdBgra32(bgra, mask, luminanceThreshold: 185);

        Assert.Equal(255, mask[0]);
    }

    [Fact]
    public void LuminanceFilter_DarkBackground_MaskedToZero()
    {
        // 1 pixel BGRA: Dark gray background (30, 30, 30, 255)
        byte[] bgra = { 30, 30, 30, 255 };
        byte[] mask = new byte[1];

        LuminanceFilter.ApplyThresholdBgra32(bgra, mask, luminanceThreshold: 185);

        Assert.Equal(0, mask[0]);
    }

    [Fact]
    public void LuminanceFilter_YellowSubtitle_PassesYellowDetection()
    {
        // 1 pixel BGRA: Yellow subtitle (B=20, G=220, R=240, A=255)
        byte[] bgra = { 20, 220, 240, 255 };
        byte[] mask = new byte[1];

        LuminanceFilter.ApplyThresholdBgra32(bgra, mask, luminanceThreshold: 220, detectYellow: true);

        Assert.Equal(255, mask[0]);
    }

    [Fact]
    public void FrameDiffDetector_IdenticalFrames_ReturnsFalse()
    {
        var detector = new FrameDiffDetector { ChangeThresholdPercent = 1.0 };
        byte[] mask = new byte[100];
        mask[10] = 255;
        mask[11] = 255;

        // First frame
        detector.HasSignificantChange(mask);

        // Same frame again -> false (No OCR needed!)
        bool hasChanged = detector.HasSignificantChange(mask);
        Assert.False(hasChanged);
    }

    [Fact]
    public void FrameDiffDetector_ChangedFrames_ReturnsTrue()
    {
        var detector = new FrameDiffDetector { ChangeThresholdPercent = 1.0 };
        byte[] mask1 = new byte[100];
        detector.HasSignificantChange(mask1);

        // Change 10 pixels out of 100 (10% diff)
        byte[] mask2 = new byte[100];
        for (int i = 0; i < 10; i++) mask2[i] = 255;

        bool hasChanged = detector.HasSignificantChange(mask2);
        Assert.True(hasChanged);
    }
}
