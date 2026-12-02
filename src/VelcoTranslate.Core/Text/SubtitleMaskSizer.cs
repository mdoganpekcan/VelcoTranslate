using VelcoTranslate.Core.Models;

namespace VelcoTranslate.Core.Text;

/// <summary>
/// Computes tight, ROI-clamped mask bounds in WPF DIPs that cover both the real source
/// subtitle bounding box (from OCR) and the translated subtitle text without blocking unused ROI space.
/// </summary>
public static class SubtitleMaskSizer
{
    public const double HorizontalPaddingDip = 24.0;
    public const double VerticalPaddingDip = 10.0;
    public const double MinMaskWidthDip = 60.0;
    public const double MinMaskHeightDip = 28.0;

    public const double TightHorizontalPaddingDip = 14.0;
    public const double TightVerticalPaddingDip = 6.0;
    private const double MaxWidthExpansionFactor = 1.18;

    private const double AvgCharWidthFactor = 0.56;
    private const double LineHeightFactor = 1.35;

    /// <summary>
    /// Computes tight, text-hugging mask bounds in WPF DIPs anchored to the actual detected
    /// OCR line bounding boxes so the mask covers only the original text (never the entire F9 ROI).
    /// </summary>
    public static OcrBounds ComputeLineAwareMaskBounds(
        IReadOnlyList<OcrBounds>? lineBounds,
        OcrBounds? unionBounds,
        string originalText,
        string translatedText,
        double roiWidthDip,
        double roiHeightDip,
        double fontSize,
        double dpiScaleX = 1.0,
        double dpiScaleY = 1.0)
    {
        double safeRoiW = Math.Max(1.0, roiWidthDip);
        double safeRoiH = Math.Max(1.0, roiHeightDip);
        double safeDpiX = dpiScaleX > 0.0 ? dpiScaleX : 1.0;
        double safeDpiY = dpiScaleY > 0.0 ? dpiScaleY : 1.0;
        double safeFontSize = fontSize > 0.0 ? fontSize : 20.0;

        OcrBounds? effectiveBounds = ComputeEffectiveUnionBounds(lineBounds, unionBounds);
        if (effectiveBounds == null || !effectiveBounds.IsValid)
        {
            return ComputeTightMaskBounds(null, originalText, translatedText, safeRoiW, safeRoiH, safeFontSize, safeDpiX, safeDpiY);
        }

        string trans = (translatedText ?? string.Empty).Trim();
        double charWidth = safeFontSize * AvgCharWidthFactor;
        double lineHeight = safeFontSize * LineHeightFactor;

        double minW = Math.Min(MinMaskWidthDip, safeRoiW);
        double minH = Math.Min(MinMaskHeightDip, safeRoiH);

        double ocrX = effectiveBounds.X / safeDpiX;
        double ocrY = effectiveBounds.Y / safeDpiY;
        double ocrW = effectiveBounds.Width / safeDpiX;
        double ocrH = effectiveBounds.Height / safeDpiY;

        double baseTightW = ocrW + TightHorizontalPaddingDip;
        double maxAllowedTightW = Math.Min(safeRoiW, Math.Max(baseTightW, baseTightW * MaxWidthExpansionFactor));

        double transSingleLineW = (trans.Length * charWidth) + TightHorizontalPaddingDip;
        double finalW = Math.Clamp(Math.Max(baseTightW, Math.Min(transSingleLineW, maxAllowedTightW)), minW, safeRoiW);

        double contentWidth = Math.Max(1.0, finalW - TightHorizontalPaddingDip);
        int transLen = Math.Max(1, trans.Length);
        int wrappedLines = Math.Max(1, (int)Math.Ceiling((transLen * charWidth) / contentWidth));
        int explicitLines = 1;
        for (int i = 0; i < trans.Length; i++)
        {
            if (trans[i] == '\n') explicitLines++;
        }
        int lineCount = Math.Max(wrappedLines, explicitLines);

        double neededTransH = (lineCount * lineHeight) + TightVerticalPaddingDip;
        double ocrTightH = ocrH + TightVerticalPaddingDip;
        double finalH = Math.Clamp(Math.Max(ocrTightH, neededTransH), minH, safeRoiH);

        double centerX = ocrX + (ocrW / 2.0);
        double centerY = ocrY + (ocrH / 2.0);

        double x = Math.Clamp(centerX - (finalW / 2.0), 0.0, Math.Max(0.0, safeRoiW - finalW));
        double y = Math.Clamp(centerY - (finalH / 2.0), 0.0, Math.Max(0.0, safeRoiH - finalH));

        return new OcrBounds(x, y, finalW, finalH);
    }

    private static OcrBounds? ComputeEffectiveUnionBounds(IReadOnlyList<OcrBounds>? lineBounds, OcrBounds? unionBounds)
    {
        if (lineBounds != null && lineBounds.Count > 0)
        {
            double minX = double.MaxValue;
            double minY = double.MaxValue;
            double maxX = double.MinValue;
            double maxY = double.MinValue;
            bool any = false;

            for (int i = 0; i < lineBounds.Count; i++)
            {
                var b = lineBounds[i];
                if (b == null || !b.IsValid) continue;
                if (b.X < minX) minX = b.X;
                if (b.Y < minY) minY = b.Y;
                if (b.X + b.Width > maxX) maxX = b.X + b.Width;
                if (b.Y + b.Height > maxY) maxY = b.Y + b.Height;
                any = true;
            }

            if (any && maxX > minX && maxY > minY)
            {
                return new OcrBounds(minX, minY, maxX - minX, maxY - minY);
            }
        }

        return unionBounds;
    }

    public static OcrBounds ComputeTightMaskBounds(
        OcrBounds? ocrBounds,
        string originalText,
        string translatedText,
        double roiWidthDip,
        double roiHeightDip,
        double fontSize,
        double dpiScaleX = 1.0,
        double dpiScaleY = 1.0)
    {
        double safeRoiW = Math.Max(1.0, roiWidthDip);
        double safeRoiH = Math.Max(1.0, roiHeightDip);
        double safeDpiX = dpiScaleX > 0.0 ? dpiScaleX : 1.0;
        double safeDpiY = dpiScaleY > 0.0 ? dpiScaleY : 1.0;
        double safeFontSize = fontSize > 0.0 ? fontSize : 20.0;

        string orig = (originalText ?? string.Empty).Trim();
        string trans = (translatedText ?? string.Empty).Trim();

        int maxCharLen = Math.Max(orig.Length, trans.Length);
        double charWidth = safeFontSize * AvgCharWidthFactor;
        double lineHeight = safeFontSize * LineHeightFactor;

        double minW = Math.Min(MinMaskWidthDip, safeRoiW);
        double minH = Math.Min(MinMaskHeightDip, safeRoiH);

        // Estimate width required so neither original nor translated text peeks out
        double estimatedWidthDip = Math.Clamp(
            (maxCharLen * charWidth) + HorizontalPaddingDip,
            minW,
            safeRoiW
        );

        // Estimate wrapped line count for the translated text inside the computed width
        double contentWidth = Math.Max(1.0, estimatedWidthDip - HorizontalPaddingDip);
        int transLen = Math.Max(1, trans.Length);
        int wrappedLines = Math.Max(1, (int)Math.Ceiling((transLen * charWidth) / contentWidth));
        int explicitLines = 1;
        for (int i = 0; i < trans.Length; i++)
        {
            if (trans[i] == '\n') explicitLines++;
        }
        int lineCount = Math.Max(wrappedLines, explicitLines);

        double estimatedHeightDip = Math.Clamp(
            (lineCount * lineHeight) + VerticalPaddingDip,
            minH,
            safeRoiH
        );

        double finalW;
        double finalH;
        double centerX;
        double centerY;

        if (ocrBounds != null && ocrBounds.IsValid)
        {
            double ocrX = ocrBounds.X / safeDpiX;
            double ocrY = ocrBounds.Y / safeDpiY;
            double ocrW = ocrBounds.Width / safeDpiX;
            double ocrH = ocrBounds.Height / safeDpiY;

            double ocrPaddedW = ocrW + HorizontalPaddingDip;
            double ocrPaddedH = ocrH + VerticalPaddingDip;

            finalW = Math.Clamp(Math.Max(ocrPaddedW, estimatedWidthDip), minW, safeRoiW);
            finalH = Math.Clamp(Math.Max(ocrPaddedH, estimatedHeightDip), minH, safeRoiH);

            centerX = ocrX + (ocrW / 2.0);
            centerY = ocrY + (ocrH / 2.0);
        }
        else
        {
            finalW = estimatedWidthDip;
            finalH = estimatedHeightDip;
            centerX = safeRoiW / 2.0;
            centerY = safeRoiH / 2.0;
        }

        double maxX = Math.Max(0.0, safeRoiW - finalW);
        double maxY = Math.Max(0.0, safeRoiH - finalH);

        double x = Math.Clamp(centerX - (finalW / 2.0), 0.0, maxX);
        double y = Math.Clamp(centerY - (finalH / 2.0), 0.0, maxY);

        return new OcrBounds(x, y, finalW, finalH);
    }
}
