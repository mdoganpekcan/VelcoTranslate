using VelcoTranslate.Core.Models;

namespace VelcoTranslate.Core.Vision;

/// <summary>
/// Zero-allocation perimeter color sampler for Chameleon Mask mode.
/// Samples pixels immediately outside the detected OCR text box and darkens them
/// so the mask blends naturally with the game scene while keeping subtitles crisp.
/// </summary>
public static class AmbientMaskColorSampler
{
    private const double DarkenFactor = 0.42;
    private const byte MaxChannelBrightness = 64;
    private const byte MaskAlpha = 0xF2; // ~95% opacity to fully occlude original text

    public static uint? SampleAmbientMaskColorArgb(
        ReadOnlySpan<byte> bgra,
        int width,
        int height,
        OcrBounds? bounds)
    {
        if (bounds == null || !bounds.IsValid || width <= 0 || height <= 0)
        {
            return null;
        }

        int requiredBytes = width * height * 4;
        if (bgra.Length < requiredBytes)
        {
            return null;
        }

        int left = Math.Clamp((int)Math.Floor(bounds.X), 0, width - 1);
        int top = Math.Clamp((int)Math.Floor(bounds.Y), 0, height - 1);
        int right = Math.Clamp((int)Math.Ceiling(bounds.X + bounds.Width), 0, width - 1);
        int bottom = Math.Clamp((int)Math.Ceiling(bounds.Y + bounds.Height), 0, height - 1);

        int outerLeft = Math.Max(0, left - 4);
        int outerRight = Math.Min(width - 1, right + 4);
        int outerTop = Math.Max(0, top - 4);
        int outerBottom = Math.Min(height - 1, bottom + 4);

        long sumR = 0;
        long sumG = 0;
        long sumB = 0;
        int count = 0;

        int stepX = Math.Max(2, (outerRight - outerLeft) / 28);
        int stepY = Math.Max(2, (outerBottom - outerTop) / 10);

        // Top and bottom perimeter strips
        int topSampleY = Math.Max(0, top - 3);
        int bottomSampleY = Math.Min(height - 1, bottom + 3);
        for (int x = outerLeft; x <= outerRight; x += stepX)
        {
            AccumulatePixel(bgra, width, x, topSampleY, ref sumR, ref sumG, ref sumB, ref count);
            AccumulatePixel(bgra, width, x, bottomSampleY, ref sumR, ref sumG, ref sumB, ref count);
        }

        // Left and right perimeter strips
        int leftSampleX = Math.Max(0, left - 3);
        int rightSampleX = Math.Min(width - 1, right + 3);
        for (int y = outerTop; y <= outerBottom; y += stepY)
        {
            AccumulatePixel(bgra, width, leftSampleX, y, ref sumR, ref sumG, ref sumB, ref count);
            AccumulatePixel(bgra, width, rightSampleX, y, ref sumR, ref sumG, ref sumB, ref count);
        }

        if (count == 0)
        {
            return null;
        }

        byte r = (byte)Math.Clamp((int)Math.Round((sumR / (double)count) * DarkenFactor), 4, MaxChannelBrightness);
        byte g = (byte)Math.Clamp((int)Math.Round((sumG / (double)count) * DarkenFactor), 4, MaxChannelBrightness);
        byte b = (byte)Math.Clamp((int)Math.Round((sumB / (double)count) * DarkenFactor), 6, MaxChannelBrightness);

        return ((uint)MaskAlpha << 24) | ((uint)r << 16) | ((uint)g << 8) | b;
    }

    private static void AccumulatePixel(
        ReadOnlySpan<byte> bgra,
        int width,
        int x,
        int y,
        ref long sumR,
        ref long sumG,
        ref long sumB,
        ref int count)
    {
        int idx = ((y * width) + x) * 4;
        sumB += bgra[idx];
        sumG += bgra[idx + 1];
        sumR += bgra[idx + 2];
        count++;
    }
}
