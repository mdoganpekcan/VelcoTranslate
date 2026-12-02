using VelcoTranslate.Core.Models;

namespace VelcoTranslate.Core.Text;

/// <summary>
/// Computes adaptive subtitle font sizing, OCR-based game font size estimation,
/// and micro-fit adjustments (+/- px) so translated text aligns naturally with in-game fonts.
/// </summary>
public static class SubtitleFontScaler
{
    public const int ShortTextMaxExclusive = 28;
    public const int NormalTextMaxInclusive = 75;
    public const int LongTextMaxInclusive = 120;

    public const double MaxAdaptiveFontSize = 48.0;
    public const double MinLongFontSize = 14.0;
    public const double MinVeryLongFontSize = 12.0;

    public const double MinAutoFontDip = 13.0;
    public const double MaxAutoFontDip = 42.0;
    private const double OcrHeightToFontDipFactor = 0.78;

    public static double CalculateAdaptiveFontSize(double baseFontSize, int textLength, bool maskModeEnabled)
    {
        if (!maskModeEnabled || baseFontSize <= 0)
        {
            return baseFontSize;
        }

        int normalizedLength = Math.Max(0, textLength);

        if (normalizedLength < ShortTextMaxExclusive)
        {
            return Math.Min(MaxAdaptiveFontSize, baseFontSize + 2.0);
        }

        if (normalizedLength <= NormalTextMaxInclusive)
        {
            return baseFontSize;
        }

        if (normalizedLength <= LongTextMaxInclusive)
        {
            return Math.Max(MinLongFontSize, baseFontSize - 2.0);
        }

        return Math.Max(MinVeryLongFontSize, baseFontSize - 4.0);
    }

    /// <summary>
    /// Estimates the game's native subtitle font size (in WPF DIPs) from detected OCR line heights
    /// with optional exponential smoothing to avoid frame-to-frame size jitter.
    /// </summary>
    public static double EstimateGameFontSizeDip(
        IReadOnlyList<OcrBounds>? lineBounds,
        OcrBounds? unionBounds,
        double dpiScaleY,
        double fallbackFontSize,
        double? previousSmoothedFontSize = null)
    {
        double safeDpiY = dpiScaleY > 0.0 ? dpiScaleY : 1.0;
        double safeFallback = fallbackFontSize > 0.0 ? fallbackFontSize : 22.0;

        double? rawLineHeightPx = null;

        if (lineBounds != null && lineBounds.Count > 0)
        {
            var heights = new List<double>(lineBounds.Count);
            for (int i = 0; i < lineBounds.Count; i++)
            {
                var lb = lineBounds[i];
                if (lb != null && lb.IsValid)
                {
                    heights.Add(lb.Height);
                }
            }

            if (heights.Count > 0)
            {
                heights.Sort();
                rawLineHeightPx = heights[heights.Count / 2];
            }
        }
        else if (unionBounds != null && unionBounds.IsValid)
        {
            rawLineHeightPx = unionBounds.Height;
        }

        if (!rawLineHeightPx.HasValue || rawLineHeightPx.Value <= 2.0)
        {
            return safeFallback;
        }

        double estimatedDip = Math.Clamp(
            (rawLineHeightPx.Value / safeDpiY) * OcrHeightToFontDipFactor,
            MinAutoFontDip,
            MaxAutoFontDip);

        if (previousSmoothedFontSize.HasValue && previousSmoothedFontSize.Value > 0.0)
        {
            estimatedDip = Math.Clamp(
                (previousSmoothedFontSize.Value * 0.65) + (estimatedDip * 0.35),
                MinAutoFontDip,
                MaxAutoFontDip);
        }

        return Math.Round(estimatedDip, 1);
    }

    /// <summary>
    /// Gently adjusts font size by a few pixels (+/-) based on translated-to-original length ratio
    /// so translated lines fit cleanly inside a tight text-hugging mask without spilling out.
    /// </summary>
    public static double CalculateMicroFitFontSize(
        double baseFontSize,
        int originalLength,
        int translatedLength,
        bool enabled)
    {
        if (!enabled || baseFontSize <= 0.0 || originalLength <= 0 || translatedLength <= 0)
        {
            return baseFontSize;
        }

        double ratio = (double)translatedLength / originalLength;
        if (ratio > 1.12)
        {
            double shrink = Math.Min(4.0, (ratio - 1.0) * 6.0);
            return Math.Round(Math.Max(MinAutoFontDip, baseFontSize - shrink), 1);
        }

        if (ratio < 0.75)
        {
            double grow = Math.Min(2.5, (0.85 - ratio) * 5.0);
            return Math.Round(Math.Min(44.0, baseFontSize + grow), 1);
        }

        return Math.Round(baseFontSize, 1);
    }
}
