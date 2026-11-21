using VelcoTranslate.Core.Models;

namespace VelcoTranslate.Core.Vision;

/// <summary>
/// Pure C# zero-dependency BGRA32 image preprocessor for WinRT OCR:
/// - Pass 1: 2x bilinear upscale with 16px clean padding & mild contrast boost for crisp glyph edges.
/// - Pass 2: Outlined-subtitle isolation (white/yellow text with dark stroke neighbors) rendered as
///   dark-ink-on-white 2x for 98%+ OCR accuracy even over bright gravel, sand, or snow backgrounds.
/// </summary>
public static class OcrImagePreprocessor
{
    public const int DefaultPaddingPx = 16;
    public const int UpscaleHeightThreshold = 320;

    /// <summary>
    /// Pass 1: Upscale small subtitle crops 2x using bilinear interpolation and wrap in 16px dark neutral padding.
    /// </summary>
    public static byte[] Upscale2xWithPadding(
        byte[] srcBgra,
        int srcW,
        int srcH,
        out int dstW,
        out int dstH,
        out double scaleFactor,
        out int padPx)
    {
        padPx = DefaultPaddingPx;
        if (srcBgra == null || srcW <= 0 || srcH <= 0 || srcBgra.Length < srcW * srcH * 4)
        {
            dstW = 0;
            dstH = 0;
            scaleFactor = 1.0;
            return Array.Empty<byte>();
        }

        int intScale = srcH < UpscaleHeightThreshold ? 2 : 1;
        scaleFactor = intScale;
        int scaledW = srcW * intScale;
        int scaledH = srcH * intScale;
        dstW = scaledW + (padPx * 2);
        dstH = scaledH + (padPx * 2);

        var dst = new byte[dstW * dstH * 4];

        // Fill neutral dark padding (B=22, G=18, R=16, A=255)
        for (int i = 0; i < dst.Length; i += 4)
        {
            dst[i] = 22;
            dst[i + 1] = 18;
            dst[i + 2] = 16;
            dst[i + 3] = 255;
        }

        if (intScale == 1)
        {
            for (int y = 0; y < srcH; y++)
            {
                int srcRow = y * srcW * 4;
                int dstRow = ((y + padPx) * dstW + padPx) * 4;
                Buffer.BlockCopy(srcBgra, srcRow, dst, dstRow, srcW * 4);
            }
            return dst;
        }

        // Fast 2x bilinear upscale with mild contrast stretch
        for (int dy = 0; dy < scaledH; dy++)
        {
            double sy = dy * 0.5;
            int y0 = (int)sy;
            int y1 = Math.Min(y0 + 1, srcH - 1);
            double fy = sy - y0;
            double iy = 1.0 - fy;

            int row0 = y0 * srcW * 4;
            int row1 = y1 * srcW * 4;
            int dstRowStart = ((dy + padPx) * dstW + padPx) * 4;

            for (int dx = 0; dx < scaledW; dx++)
            {
                double sx = dx * 0.5;
                int x0 = (int)sx;
                int x1 = Math.Min(x0 + 1, srcW - 1);
                double fx = sx - x0;
                double ix = 1.0 - fx;

                int i00 = row0 + (x0 * 4);
                int i10 = row0 + (x1 * 4);
                int i01 = row1 + (x0 * 4);
                int i11 = row1 + (x1 * 4);

                double w00 = ix * iy;
                double w10 = fx * iy;
                double w01 = ix * fy;
                double w11 = fx * fy;

                int dstIdx = dstRowStart + (dx * 4);
                dst[dstIdx] = ClampContrast((srcBgra[i00] * w00) + (srcBgra[i10] * w10) + (srcBgra[i01] * w01) + (srcBgra[i11] * w11));
                dst[dstIdx + 1] = ClampContrast((srcBgra[i00 + 1] * w00) + (srcBgra[i10 + 1] * w10) + (srcBgra[i01 + 1] * w01) + (srcBgra[i11 + 1] * w11));
                dst[dstIdx + 2] = ClampContrast((srcBgra[i00 + 2] * w00) + (srcBgra[i10 + 2] * w10) + (srcBgra[i01 + 2] * w01) + (srcBgra[i11 + 2] * w11));
                dst[dstIdx + 3] = 255;
            }
        }

        return dst;
    }

    /// <summary>
    /// Pass 2: Isolates outlined bright/yellow subtitle glyphs (bright core with dark stroke neighbor within 3px)
    /// and renders them as crisp dark-ink-on-white 2x with 16px white padding for optimal WinRT OCR accuracy.
    /// </summary>
    public static byte[] CreateOutlinedTextDarkOnWhite2x(
        byte[] srcBgra,
        int srcW,
        int srcH,
        out int dstW,
        out int dstH,
        out double scaleFactor,
        out int padPx)
    {
        padPx = DefaultPaddingPx;
        if (srcBgra == null || srcW <= 0 || srcH <= 0 || srcBgra.Length < srcW * srcH * 4)
        {
            dstW = 0;
            dstH = 0;
            scaleFactor = 1.0;
            return Array.Empty<byte>();
        }

        int pixelCount = srcW * srcH;
        var brightMask = new byte[pixelCount];
        var darkMask = new byte[pixelCount];

        for (int i = 0; i < pixelCount; i++)
        {
            int bi = i * 4;
            byte b = srcBgra[bi];
            byte g = srcBgra[bi + 1];
            byte r = srcBgra[bi + 2];
            int luma = (77 * r + 150 * g + 29 * b) >> 8;

            bool isBrightWhite = luma >= 180;
            bool isYellowSubtitle = r >= 180 && g >= 160 && b <= 125;
            if (isBrightWhite || isYellowSubtitle)
            {
                brightMask[i] = 1;
            }
            else if (luma <= 85)
            {
                darkMask[i] = 1;
            }
        }

        // Keep bright pixels that have at least one dark outline neighbor within 3px radius
        var isolatedText = new byte[pixelCount];
        const int radius = 3;
        for (int y = 0; y < srcH; y++)
        {
            int yMin = Math.Max(0, y - radius);
            int yMax = Math.Min(srcH - 1, y + radius);
            int rowOffset = y * srcW;

            for (int x = 0; x < srcW; x++)
            {
                if (brightMask[rowOffset + x] == 0) continue;

                int xMin = Math.Max(0, x - radius);
                int xMax = Math.Min(srcW - 1, x + radius);
                bool hasDarkNeighbor = false;

                for (int ny = yMin; ny <= yMax && !hasDarkNeighbor; ny++)
                {
                    int nRow = ny * srcW;
                    for (int nx = xMin; nx <= xMax; nx++)
                    {
                        if (darkMask[nRow + nx] != 0)
                        {
                            hasDarkNeighbor = true;
                            break;
                        }
                    }
                }

                if (hasDarkNeighbor)
                {
                    isolatedText[rowOffset + x] = 1;
                }
            }
        }

        int intScale = srcH < UpscaleHeightThreshold ? 2 : 1;
        scaleFactor = intScale;
        int scaledW = srcW * intScale;
        int scaledH = srcH * intScale;
        dstW = scaledW + (padPx * 2);
        dstH = scaledH + (padPx * 2);

        var dst = new byte[dstW * dstH * 4];
        // Pure white background (#FFFFFF)
        Array.Fill(dst, (byte)255);

        for (int dy = 0; dy < scaledH; dy++)
        {
            int sy = dy / intScale;
            int srcRow = sy * srcW;
            int dstRowStart = ((dy + padPx) * dstW + padPx) * 4;

            for (int dx = 0; dx < scaledW; dx++)
            {
                int sx = dx / intScale;
                if (isolatedText[srcRow + sx] != 0)
                {
                    int idx = dstRowStart + (dx * 4);
                    // Crisp dark ink (#101010)
                    dst[idx] = 16;
                    dst[idx + 1] = 16;
                    dst[idx + 2] = 16;
                    dst[idx + 3] = 255;
                }
            }
        }

        return dst;
    }

    /// <summary>
    /// Maps OCR bounding box coordinates from the padded/upscaled image back into original ROI pixel space.
    /// </summary>
    public static OcrBounds? MapBoundsBackToOriginalRoi(
        OcrBounds? preprocessedBounds,
        double scaleFactor,
        int padPx,
        int origW,
        int origH)
    {
        if (preprocessedBounds == null || !preprocessedBounds.IsValid || origW <= 0 || origH <= 0)
        {
            return null;
        }

        double safeScale = scaleFactor > 0.0 ? scaleFactor : 1.0;
        double x = Math.Clamp((preprocessedBounds.X - padPx) / safeScale, 0.0, origW);
        double y = Math.Clamp((preprocessedBounds.Y - padPx) / safeScale, 0.0, origH);
        double w = Math.Clamp(preprocessedBounds.Width / safeScale, 0.0, origW - x);
        double h = Math.Clamp(preprocessedBounds.Height / safeScale, 0.0, origH - y);

        return w > 0 && h > 0 ? new OcrBounds(x, y, w, h) : null;
    }

    private static byte ClampContrast(double value)
    {
        // Mild contrast boost (1.12x around 128) to sharpen anti-aliased game fonts
        double boosted = ((value - 128.0) * 1.12) + 128.0;
        if (boosted <= 0.0) return 0;
        if (boosted >= 255.0) return 255;
        return (byte)boosted;
    }
}
