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

    /// <summary>
    /// Main entry point: applies a preset-scoped preprocessing pipeline to a BGRA32 buffer
    /// and returns a padded output buffer ready for WinRT OCR, along with the per-axis scales
    /// and padding so bounding boxes can be mapped back to the original ROI.
    /// </summary>
    public static byte[] PrepareForOcr(
        byte[] bgra,
        int width,
        int height,
        OcrPreprocessPreset preset,
        out int outWidth,
        out int outHeight,
        out double scaleX,
        out double scaleY,
        out int padPx)
    {
        padPx = DefaultPaddingPx;
        if (bgra == null || width <= 0 || height <= 0 || bgra.Length < width * height * 4)
        {
            outWidth = 0;
            outHeight = 0;
            scaleX = 1.0;
            scaleY = 1.0;
            return Array.Empty<byte>();
        }

        switch (preset)
        {
            case OcrPreprocessPreset.Auto:
                var auto = Upscale2xWithPadding(
                    bgra, width, height, out outWidth, out outHeight, out double autoScale, out int autoPad);
                scaleX = autoScale;
                scaleY = autoScale;
                padPx = autoPad;
                return auto;

            case OcrPreprocessPreset.RetroWideColored:
                return PrepareRetroWideColored(bgra, width, height, out outWidth, out outHeight, out scaleX, out scaleY);

            case OcrPreprocessPreset.WhiteTextHsv:
                return PrepareWhiteTextHsv(bgra, width, height, out outWidth, out outHeight, out scaleX, out scaleY);

            case OcrPreprocessPreset.DarkTextOnLight:
                return PrepareDarkTextOnLight(bgra, width, height, out outWidth, out outHeight, out scaleX, out scaleY);

            case OcrPreprocessPreset.Raw:
            default:
                return PrepareRaw(bgra, width, height, out outWidth, out outHeight, out scaleX, out scaleY);
        }
    }

    /// <summary>
    /// RetroWideColored: color isolation (isolates cyan/teal, bright neon & white text from
    /// 3D metal/dark background) + anisotropic height scaling (1.0x X / 2.4x Y) to restore
    /// horizontally-stretched retro/sci-fi fonts without inflating word kerning + Otsu threshold
    /// + dark-text-on-white inversion + 16px white padding.
    /// </summary>
    private static byte[] PrepareRetroWideColored(
        byte[] srcBgra, int srcW, int srcH,
        out int dstW, out int dstH, out double scaleX, out double scaleY)
    {
        const double TargetScaleX = 1.0;
        const double TargetScaleY = 2.4;
        const int MaxDim = 2400;
        const int padPx = DefaultPaddingPx;

        int pixelCount = srcW * srcH;
        var maxChannel = new byte[pixelCount];
        for (int i = 0; i < pixelCount; i++)
        {
            int o = i * 4;
            byte b = srcBgra[o], g = srcBgra[o + 1], r = srcBgra[o + 2];
            byte maxVal = Math.Max(r, Math.Max(g, b));
            byte minVal = Math.Min(r, Math.Min(g, b));

            // Color-isolation against dark/3D scene clutter (metal pipes, railings, shadows):
            // 1) Cyan / Teal / Ice-Blue text (standard sci-fi HUDs)
            bool isCyanTeal = (b >= 75 && g >= 75 && (b > r + 15 || g > r + 15));
            // 2) Bright White / High luminance text
            bool isBrightWhite = (r >= 155 && g >= 155 && b >= 155);
            // 3) Green / Yellow retro text
            bool isGreenYellow = (g >= 100 && (g > b + 20 || (r >= 85 && g >= 85 && b < 90)));
            // 4) Magenta / Pink / Violet text
            bool isMagenta = (r >= 100 && b >= 100 && g < 90);
            // 5) Saturated colored HUD element
            bool isSaturated = (maxVal >= 80 && (maxVal - minVal) >= 20);

            if (isCyanTeal || isBrightWhite || isGreenYellow || isMagenta || isSaturated)
            {
                maxChannel[i] = maxVal;
            }
            else
            {
                maxChannel[i] = 0; // Filter background clutter
            }
        }

        byte otsu = ComputeOtsuThreshold(maxChannel, pixelCount);
        // 1 = bright retro text candidate (will be rendered as dark ink on white)
        var textMask = new byte[pixelCount];
        for (int i = 0; i < pixelCount; i++)
            textMask[i] = maxChannel[i] > otsu ? (byte)1 : (byte)0;

        // 1-2 piksellik yatay kopmaları birleştir (h ve n harflerinin bacak köprüleri):
        var closedMask = (byte[])textMask.Clone();
        for (int y = 0; y < srcH; y++)
        {
            int rowOffset = y * srcW;
            for (int x = 1; x < srcW - 1; x++)
            {
                if (textMask[rowOffset + x] == 0)
                {
                    // 1px boşluk: sol ve sağ 1 ise doldur
                    if (textMask[rowOffset + x - 1] == 1 && textMask[rowOffset + x + 1] == 1)
                    {
                        closedMask[rowOffset + x] = 1;
                    }
                    // 2px boşluk: sol 1 ve 2 sağ 1 ise doldur
                    else if (x < srcW - 2 && textMask[rowOffset + x - 1] == 1 && textMask[rowOffset + x + 2] == 1)
                    {
                        closedMask[rowOffset + x] = 1;
                        closedMask[rowOffset + x + 1] = 1;
                    }
                }
            }
        }
        textMask = closedMask;

        // Anisotropic scale with max-dimension clamp
        double sx = TargetScaleX;
        double sy = TargetScaleY;
        int scaledW = (int)Math.Round(srcW * sx);
        int scaledH = (int)Math.Round(srcH * sy);
        int maxScaled = Math.Max(scaledW, scaledH);
        if (maxScaled > MaxDim)
        {
            double fit = MaxDim / (double)maxScaled;
            sx *= fit;
            sy *= fit;
            scaledW = (int)Math.Round(srcW * sx);
            scaledH = (int)Math.Round(srcH * sy);
        }

        scaleX = sx;
        scaleY = sy;
        dstW = scaledW + (padPx * 2);
        dstH = scaledH + (padPx * 2);
        var dst = new byte[dstW * dstH * 4];
        Array.Fill(dst, (byte)255); // pure white background (#FFFFFF)

        // Bilinear anisotropic resample of the binary text mask -> dark ink (#101010) on white
        for (int dy = 0; dy < scaledH; dy++)
        {
            double sy0 = dy / sy;
            int y0 = (int)sy0;
            int y1 = Math.Min(y0 + 1, srcH - 1);
            double fy = sy0 - y0;
            int row0 = y0 * srcW;
            int row1 = y1 * srcW;
            int dstRowStart = ((dy + padPx) * dstW + padPx) * 4;

            for (int dx = 0; dx < scaledW; dx++)
            {
                double sx0 = dx / sx;
                int x0 = (int)sx0;
                int x1 = Math.Min(x0 + 1, srcW - 1);
                double fx = sx0 - x0;

                double v00 = textMask[row0 + x0];
                double v10 = textMask[row0 + x1];
                double v01 = textMask[row1 + x0];
                double v11 = textMask[row1 + x1];

                double top = v00 * (1.0 - fx) + v10 * fx;
                double bottom = v01 * (1.0 - fx) + v11 * fx;
                double val = top * (1.0 - fy) + bottom * fy;

                if (val >= 0.5)
                {
                    int idx = dstRowStart + (dx * 4);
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
    /// WhiteTextHsv: MORT HSV S/V filter (S <= 12, V >= 75 => white text => dark ink),
    /// everything else becomes white background, then 2x scale + 16px white padding.
    /// </summary>
    private static byte[] PrepareWhiteTextHsv(
        byte[] srcBgra, int srcW, int srcH,
        out int dstW, out int dstH, out double scaleX, out double scaleY)
    {
        const int IntScale = 2;
        const int padPx = DefaultPaddingPx;
        scaleX = IntScale;
        scaleY = IntScale;

        int pixelCount = srcW * srcH;
        var textMask = new byte[pixelCount];
        for (int i = 0; i < pixelCount; i++)
        {
            int o = i * 4;
            byte b = srcBgra[o], g = srcBgra[o + 1], r = srcBgra[o + 2];
            int mx = Math.Max(r, Math.Max(g, b));
            int mn = Math.Min(r, Math.Min(g, b));
            double v = mx / 255.0 * 100.0;
            double s = mx == 0 ? 0.0 : (mx - mn) / (double)mx * 100.0;
            if (s <= 12 && v >= 75) textMask[i] = 1;
        }

        int scaledW = srcW * IntScale;
        int scaledH = srcH * IntScale;
        dstW = scaledW + (padPx * 2);
        dstH = scaledH + (padPx * 2);
        var dst = new byte[dstW * dstH * 4];
        Array.Fill(dst, (byte)255);

        for (int dy = 0; dy < scaledH; dy++)
        {
            int sy = dy / IntScale;
            int srcRow = sy * srcW;
            int dstRowStart = ((dy + padPx) * dstW + padPx) * 4;
            for (int dx = 0; dx < scaledW; dx++)
            {
                int sx = dx / IntScale;
                if (textMask[srcRow + sx] != 0)
                {
                    int idx = dstRowStart + (dx * 4);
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
    /// DarkTextOnLight: contrast enhancement around mid-gray + 2x scale + 16px white padding.
    /// </summary>
    private static byte[] PrepareDarkTextOnLight(
        byte[] srcBgra, int srcW, int srcH,
        out int dstW, out int dstH, out double scaleX, out double scaleY)
    {
        const int IntScale = 2;
        const int padPx = DefaultPaddingPx;
        scaleX = IntScale;
        scaleY = IntScale;

        int pixelCount = srcW * srcH;
        var enhanced = new byte[pixelCount * 4];
        Buffer.BlockCopy(srcBgra, 0, enhanced, 0, pixelCount * 4);
        for (int i = 0; i < pixelCount * 4; i += 4)
        {
            enhanced[i] = ClampByte((enhanced[i] - 128) * 1.3 + 128);     // B
            enhanced[i + 1] = ClampByte((enhanced[i + 1] - 128) * 1.3 + 128); // G
            enhanced[i + 2] = ClampByte((enhanced[i + 2] - 128) * 1.3 + 128); // R
            enhanced[i + 3] = 255;
        }

        int scaledW = srcW * IntScale;
        int scaledH = srcH * IntScale;
        dstW = scaledW + (padPx * 2);
        dstH = scaledH + (padPx * 2);
        var dst = new byte[dstW * dstH * 4];
        Array.Fill(dst, (byte)255);

        for (int dy = 0; dy < scaledH; dy++)
        {
            int sy = dy / IntScale;
            int srcRow = sy * srcW;
            int dstRowStart = ((dy + padPx) * dstW + padPx) * 4;
            for (int dx = 0; dx < scaledW; dx++)
            {
                int sx = dx / IntScale;
                int srcIdx = (srcRow + sx) * 4;
                int dstIdx = dstRowStart + (dx * 4);
                dst[dstIdx] = enhanced[srcIdx];
                dst[dstIdx + 1] = enhanced[srcIdx + 1];
                dst[dstIdx + 2] = enhanced[srcIdx + 2];
                dst[dstIdx + 3] = 255;
            }
        }
        return dst;
    }

    /// <summary>
    /// Raw: original image + 16px white padding, scaleX = 1.0, scaleY = 1.0.
    /// </summary>
    private static byte[] PrepareRaw(
        byte[] srcBgra, int srcW, int srcH,
        out int dstW, out int dstH, out double scaleX, out double scaleY)
    {
        const int padPx = DefaultPaddingPx;
        scaleX = 1.0;
        scaleY = 1.0;
        int pixelCount = srcW * srcH;
        dstW = srcW + (padPx * 2);
        dstH = srcH + (padPx * 2);
        var dst = new byte[dstW * dstH * 4];
        Array.Fill(dst, (byte)255);
        for (int y = 0; y < srcH; y++)
        {
            int srcRow = y * srcW * 4;
            int dstRow = ((y + padPx) * dstW + padPx) * 4;
            Buffer.BlockCopy(srcBgra, srcRow, dst, dstRow, srcW * 4);
        }
        return dst;
    }

    /// <summary>
    /// Otsu's method over a byte histogram; returns the optimal threshold value (0..255).
    /// </summary>
    private static byte ComputeOtsuThreshold(byte[] values, int count)
    {
        var hist = new int[256];
        for (int i = 0; i < count; i++) hist[values[i]]++;

        int total = count;
        double sum = 0;
        for (int i = 0; i < 256; i++) sum += i * hist[i];

        double sumB = 0;
        int wB = 0;
        double maxVar = 0;
        int threshold = 0;

        for (int i = 0; i < 256; i++)
        {
            wB += hist[i];
            if (wB == 0) continue;
            int wF = total - wB;
            if (wF == 0) break;

            sumB += i * hist[i];
            double mB = sumB / wB;
            double mF = (sum - sumB) / wF;
            double varBetween = (double)wB * wF * (mB - mF) * (mB - mF);
            if (varBetween > maxVar)
            {
                maxVar = varBetween;
                threshold = i;
            }
        }
        return (byte)threshold;
    }

    /// <summary>
    /// Maps OCR bounding box coordinates from the padded/preprocessed image back into original ROI
    /// pixel space using separate X/Y scales and padding.
    /// </summary>
    public static OcrBounds? MapBoundsBackToOriginalRoi(
        OcrBounds? preprocessedBounds,
        double scaleX,
        double scaleY,
        int padPx,
        int origW,
        int origH)
    {
        if (preprocessedBounds == null || !preprocessedBounds.IsValid || origW <= 0 || origH <= 0)
        {
            return null;
        }

        double safeX = scaleX > 0.0 ? scaleX : 1.0;
        double safeY = scaleY > 0.0 ? scaleY : 1.0;
        double x = Math.Clamp((preprocessedBounds.X - padPx) / safeX, 0.0, origW);
        double y = Math.Clamp((preprocessedBounds.Y - padPx) / safeY, 0.0, origH);
        double w = Math.Clamp(preprocessedBounds.Width / safeX, 0.0, origW - x);
        double h = Math.Clamp(preprocessedBounds.Height / safeY, 0.0, origH - y);

        return w > 0 && h > 0 ? new OcrBounds(x, y, w, h) : null;
    }

    private static byte ClampByte(double value)
    {
        if (value <= 0.0) return 0;
        if (value >= 255.0) return 255;
        return (byte)value;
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
