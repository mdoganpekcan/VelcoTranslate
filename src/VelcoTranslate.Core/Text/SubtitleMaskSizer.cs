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

    private const double AvgCharWidthFactor = 0.56;
    private const double LineHeightFactor = 1.35;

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
