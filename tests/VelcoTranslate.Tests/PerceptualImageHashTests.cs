using System;
using VelcoTranslate.Core.Vision;
using Xunit;

namespace VelcoTranslate.Tests;

public class PerceptualImageHashTests
{
    [Fact]
    public void ComputeDHash64_UniformOrInvalidInput_ReturnsZero()
    {
        Assert.Equal(0UL, PerceptualImageHash.ComputeDHash64(ReadOnlySpan<byte>.Empty, 0, 0));
        Assert.Equal(0UL, PerceptualImageHash.ComputeDHash64(new byte[16], -4, 4));
        Assert.Equal(0UL, PerceptualImageHash.ComputeDHash64(new byte[16], 4, -4));
        Assert.Equal(0UL, PerceptualImageHash.ComputeDHash64(new byte[10], 4, 4)); // buffer shorter than width * height

        var allBlack = new byte[128 * 64];
        Assert.Equal(0UL, PerceptualImageHash.ComputeDHash64(allBlack, 128, 64));

        var allWhite = new byte[128 * 64];
        Array.Fill(allWhite, (byte)255);
        Assert.Equal(0UL, PerceptualImageHash.ComputeDHash64(allWhite, 128, 64));
    }

    [Fact]
    public void ComputeDHash64_IdenticalMasks_ProduceIdenticalNonZeroHash()
    {
        const int width = 360;
        const int height = 80;
        var maskA = CreateSubtitleMask(width, height, shiftX: 0, shiftY: 0, patternSeed: 1);
        var maskB = CreateSubtitleMask(width, height, shiftX: 0, shiftY: 0, patternSeed: 1);

        ulong hashA = PerceptualImageHash.ComputeDHash64(maskA, width, height);
        ulong hashB = PerceptualImageHash.ComputeDHash64(maskB, width, height);

        Assert.NotEqual(0UL, hashA);
        Assert.Equal(hashA, hashB);
        Assert.Equal(0, PerceptualImageHash.HammingDistance(hashA, hashB));
    }

    [Fact]
    public void ComputeDHash64_SmallShimmerShift_StaysWithinHammingThreshold4()
    {
        const int width = 360;
        const int height = 80;
        var baseline = CreateSubtitleMask(width, height, shiftX: 0, shiftY: 0, patternSeed: 1);
        var shifted1Px = CreateSubtitleMask(width, height, shiftX: 1, shiftY: 1, patternSeed: 1);
        var shifted2Px = CreateSubtitleMask(width, height, shiftX: 2, shiftY: -1, patternSeed: 1);

        ulong baseHash = PerceptualImageHash.ComputeDHash64(baseline, width, height);
        ulong hash1 = PerceptualImageHash.ComputeDHash64(shifted1Px, width, height);
        ulong hash2 = PerceptualImageHash.ComputeDHash64(shifted2Px, width, height);

        Assert.True(PerceptualImageHash.HammingDistance(baseHash, hash1) <= 4,
            $"Expected 1px shimmer Hamming distance <= 4, got {PerceptualImageHash.HammingDistance(baseHash, hash1)}");
        Assert.True(PerceptualImageHash.HammingDistance(baseHash, hash2) <= 4,
            $"Expected 2px shimmer Hamming distance <= 4, got {PerceptualImageHash.HammingDistance(baseHash, hash2)}");
    }

    [Fact]
    public void ComputeDHash64_DistinctSubtitlePatterns_HaveHighHammingDistance()
    {
        const int width = 360;
        const int height = 80;
        var maskA = CreateSubtitleMask(width, height, shiftX: 0, shiftY: 0, patternSeed: 1);
        var maskB = CreateSubtitleMask(width, height, shiftX: 0, shiftY: 0, patternSeed: 2);

        ulong hashA = PerceptualImageHash.ComputeDHash64(maskA, width, height);
        ulong hashB = PerceptualImageHash.ComputeDHash64(maskB, width, height);

        int dist = PerceptualImageHash.HammingDistance(hashA, hashB);
        Assert.True(dist > 4, $"Expected distinct masks to have Hamming distance > 4, got {dist}");
    }

    [Fact]
    public void ComputeDHash64_AllocatesZeroBytesOnHeap()
    {
        const int width = 320;
        const int height = 80;
        var mask = CreateSubtitleMask(width, height, shiftX: 0, shiftY: 0, patternSeed: 1);

        // Warm up JIT
        _ = PerceptualImageHash.ComputeDHash64(mask, width, height);

        long before = GC.GetAllocatedBytesForCurrentThread();
        ulong sink = 0;
        for (int i = 0; i < 100; i++)
        {
            sink ^= PerceptualImageHash.ComputeDHash64(mask, width, height);
        }
        long after = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(0L, after - before);
        Assert.Equal(0UL, sink); // 100 identical XORs cancel out
    }

    [Fact]
    public void HammingDistance_ReturnsExactBitDifferenceCount()
    {
        Assert.Equal(0, PerceptualImageHash.HammingDistance(0UL, 0UL));
        Assert.Equal(0, PerceptualImageHash.HammingDistance(0xF0F0F0F0F0F0F0F0UL, 0xF0F0F0F0F0F0F0F0UL));
        Assert.Equal(1, PerceptualImageHash.HammingDistance(0UL, 1UL << 63));
        Assert.Equal(4, PerceptualImageHash.HammingDistance(0b1010_0101UL, 0b1111_0000UL));
        Assert.Equal(64, PerceptualImageHash.HammingDistance(0UL, ulong.MaxValue));
    }

    private static byte[] CreateSubtitleMask(int width, int height, int shiftX, int shiftY, int patternSeed)
    {
        var mask = new byte[width * height];

        if (patternSeed == 1)
        {
            // Simulated multi-word subtitle line with realistic glyph strokes
            DrawWord(mask, width, height, 28 + shiftX, 16 + shiftY, glyphCount: 6, glyphW: 8, glyphH: 18, spacing: 3);
            DrawWord(mask, width, height, 108 + shiftX, 16 + shiftY, glyphCount: 4, glyphW: 9, glyphH: 18, spacing: 3);
            DrawWord(mask, width, height, 212 + shiftX, 16 + shiftY, glyphCount: 7, glyphW: 8, glyphH: 18, spacing: 3);
            DrawWord(mask, width, height, 52 + shiftX, 46 + shiftY, glyphCount: 8, glyphW: 9, glyphH: 18, spacing: 3);
            DrawWord(mask, width, height, 192 + shiftX, 46 + shiftY, glyphCount: 5, glyphW: 8, glyphH: 18, spacing: 3);
        }
        else
        {
            // Distinct subtitle layout with different word positions and lengths
            DrawWord(mask, width, height, 148 + shiftX, 14 + shiftY, glyphCount: 7, glyphW: 9, glyphH: 18, spacing: 3);
            DrawWord(mask, width, height, 268 + shiftX, 14 + shiftY, glyphCount: 5, glyphW: 8, glyphH: 18, spacing: 3);
            DrawWord(mask, width, height, 18 + shiftX, 46 + shiftY, glyphCount: 5, glyphW: 8, glyphH: 18, spacing: 3);
            DrawWord(mask, width, height, 126 + shiftX, 46 + shiftY, glyphCount: 3, glyphW: 9, glyphH: 18, spacing: 3);
            DrawWord(mask, width, height, 246 + shiftX, 46 + shiftY, glyphCount: 8, glyphW: 8, glyphH: 18, spacing: 3);
        }

        return mask;
    }

    private static void DrawWord(byte[] mask, int width, int height, int startX, int startY, int glyphCount, int glyphW, int glyphH, int spacing)
    {
        for (int g = 0; g < glyphCount; g++)
        {
            int gx = startX + g * (glyphW + spacing);
            // Vertical stem + horizontal crossbar to mimic text strokes
            FillRect(mask, width, height, gx, startY, 3, glyphH);
            FillRect(mask, width, height, gx, startY + (g % 2 == 0 ? 0 : glyphH / 2), glyphW, 3);
            if (g % 3 == 0)
            {
                FillRect(mask, width, height, gx + glyphW - 3, startY, 3, glyphH);
            }
        }
    }

    private static void FillRect(byte[] mask, int width, int height, int x, int y, int w, int h)
    {
        int xStart = Math.Max(0, x);
        int yStart = Math.Max(0, y);
        int xEnd = Math.Min(width, x + w);
        int yEnd = Math.Min(height, y + h);

        for (int row = yStart; row < yEnd; row++)
        {
            int offset = row * width;
            for (int col = xStart; col < xEnd; col++)
            {
                mask[offset + col] = 255;
            }
        }
    }
}
