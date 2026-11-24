using System.Numerics;
using System.Runtime.CompilerServices;

namespace VelcoTranslate.Core.Vision;

/// <summary>
/// Zero-allocation 64-bit perceptual difference hash (dHash) over luminance/subtitle masks.
/// Downsamples a 2D grayscale/binary mask to a 9x8 grid and encodes 64 horizontal gradient bits.
/// </summary>
public static class PerceptualImageHash
{
    private const int GridCols = 9;
    private const int GridRows = 8;

    /// <summary>
    /// Computes a 64-bit horizontal gradient dHash from an 8-bit row-major mask buffer
    /// with zero heap allocations.
    /// </summary>
    /// <param name="mask">Row-major 8-bit pixel buffer of at least <paramref name="width"/> * <paramref name="height"/> bytes.</param>
    /// <param name="width">Image width in pixels.</param>
    /// <param name="height">Image height in pixels.</param>
    /// <returns>64-bit perceptual hash, or 0 if dimensions/buffer are invalid.</returns>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static ulong ComputeDHash64(ReadOnlySpan<byte> mask, int width, int height)
    {
        if (width <= 0 || height <= 0 || mask.IsEmpty)
        {
            return 0UL;
        }

        if ((long)width * height > mask.Length)
        {
            return 0UL;
        }

        Span<int> rowSums = stackalloc int[GridCols];
        Span<int> rowCounts = stackalloc int[GridCols];

        ulong hash = 0UL;

        for (int gy = 0; gy < GridRows; gy++)
        {
            int y0 = (gy * height) / GridRows;
            int y1 = ((gy + 1) * height) / GridRows;
            if (y1 <= y0)
            {
                y1 = y0 < height ? y0 + 1 : height;
            }

            int ySpan = y1 - y0;
            if (ySpan <= 0)
            {
                continue;
            }

            for (int gx = 0; gx < GridCols; gx++)
            {
                int x0 = (gx * width) / GridCols;
                int x1 = ((gx + 1) * width) / GridCols;
                if (x1 <= x0)
                {
                    x1 = x0 < width ? x0 + 1 : width;
                }

                int xSpan = x1 - x0;
                if (xSpan <= 0)
                {
                    rowSums[gx] = 0;
                    rowCounts[gx] = 1;
                    continue;
                }

                int sum = 0;
                for (int y = y0; y < y1; y++)
                {
                    int rowOffset = y * width;
                    for (int x = x0; x < x1; x++)
                    {
                        sum += mask[rowOffset + x];
                    }
                }

                rowSums[gx] = sum;
                rowCounts[gx] = xSpan * ySpan;
            }

            int rowBitOffset = gy * 8;
            for (int gx = 0; gx < 8; gx++)
            {
                // Cross-multiply to compare exact cell averages without division rounding bias:
                // (rowSums[gx] / rowCounts[gx]) > (rowSums[gx + 1] / rowCounts[gx + 1])
                if ((long)rowSums[gx] * rowCounts[gx + 1] > (long)rowSums[gx + 1] * rowCounts[gx])
                {
                    hash |= 1UL << (rowBitOffset + gx);
                }
            }
        }

        return hash;
    }

    /// <summary>
    /// Computes the Hamming distance (number of differing bits) between two 64-bit perceptual hashes.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int HammingDistance(ulong a, ulong b)
    {
        return BitOperations.PopCount(a ^ b);
    }
}
