using System.Runtime.CompilerServices;

namespace VelcoTranslate.Core.Vision;

public static class LuminanceFilter
{
    /// <summary>
    /// Applies luminance thresholding and color masking (white & yellow subtitles) to a 32-bit BGRA buffer.
    /// Pixels passing the threshold are set to 255 (white), others to 0 (black).
    /// Works in-place or copies into a destination 8-bit or 32-bit mask buffer.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization | MethodImplOptions.AggressiveInlining)]
    public static void ApplyThresholdBgra32(
        ReadOnlySpan<byte> sourceBgra,
        Span<byte> destinationMask,
        byte luminanceThreshold = 185,
        bool detectYellow = true,
        bool useMaxChannel = false)
    {
        int pixelCount = sourceBgra.Length / 4;
        int destLength = Math.Min(pixelCount, destinationMask.Length);

        for (int i = 0; i < destLength; i++)
        {
            int srcOffset = i * 4;
            byte b = sourceBgra[srcOffset];
            byte g = sourceBgra[srcOffset + 1];
            byte r = sourceBgra[srcOffset + 2];

            // Standard ITU-R BT.601 Luminance calculation: Y = 0.299*R + 0.587*G + 0.114*B
            // Integer approximation: (r*77 + g*150 + b*29) >> 8
            // With useMaxChannel == true, use Math.Max(r, g, b) so cyan retro text
            // (e.g. R=123, G=168, B=197) is preserved above threshold.
            int y = useMaxChannel
                ? Math.Max(r, Math.Max(g, b))
                : (r * 77 + g * 150 + b * 29) >> 8;

            bool isSubtitlePixel = y >= luminanceThreshold;

            // Optional check for classic yellow gaming subtitles (e.g. Witcher 3, Cyberpunk 2077)
            if (!isSubtitlePixel && detectYellow)
            {
                // Yellow: high Red and Green, significantly lower Blue
                if (r > 160 && g > 140 && b < 120 && (r - b > 50))
                {
                    isSubtitlePixel = true;
                }
            }

            destinationMask[i] = isSubtitlePixel ? (byte)255 : (byte)0;
        }
    }
}
