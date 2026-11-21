namespace VelcoTranslate.Core.Text;

/// <summary>
/// Computes adaptive subtitle font sizing based on text length when Mask Mode is active,
/// keeping short lines crisp and long lines readable inside the exact ROI box.
/// </summary>
public static class SubtitleFontScaler
{
    public const int ShortTextMaxExclusive = 28;
    public const int NormalTextMaxInclusive = 75;
    public const int LongTextMaxInclusive = 120;

    public const double MaxAdaptiveFontSize = 48.0;
    public const double MinLongFontSize = 14.0;
    public const double MinVeryLongFontSize = 12.0;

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
}
