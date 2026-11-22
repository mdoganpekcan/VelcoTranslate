using System;
using VelcoTranslate.Core.Vision;
using Xunit;

namespace VelcoTranslate.Tests;

public class ImageEncoderTests
{
    [Fact]
    public void ToJpegBytes_ValidBgra_ReturnsValidJpegHeader()
    {
        int width = 10;
        int height = 10;
        byte[] bgra = new byte[width * height * 4];
        for (int i = 0; i < bgra.Length; i += 4)
        {
            bgra[i] = 255;     // B
            bgra[i + 1] = 128; // G
            bgra[i + 2] = 64;  // R
            bgra[i + 3] = 255; // A
        }

        byte[] jpeg = ImageEncoder.ToJpegBytes(bgra, width, height, quality: 80);

        Assert.NotEmpty(jpeg);
        Assert.True(jpeg.Length > 10);
        // JPEG magic header: 0xFF, 0xD8, 0xFF
        Assert.Equal(0xFF, jpeg[0]);
        Assert.Equal(0xD8, jpeg[1]);
        Assert.Equal(0xFF, jpeg[2]);
    }

    [Fact]
    public void ToJpegBase64_ValidBgra_ReturnsBase64EncodedJpeg()
    {
        int width = 8;
        int height = 8;
        byte[] bgra = new byte[width * height * 4];
        Array.Fill(bgra, (byte)200);

        string base64 = ImageEncoder.ToJpegBase64(bgra, width, height);

        Assert.False(string.IsNullOrWhiteSpace(base64));
        byte[] decoded = Convert.FromBase64String(base64);
        Assert.Equal(0xFF, decoded[0]);
        Assert.Equal(0xD8, decoded[1]);
        Assert.Equal(0xFF, decoded[2]);
    }

    [Fact]
    public void ToJpegBytes_InvalidInputs_ReturnsEmptyArrayWithoutException()
    {
        Assert.Empty(ImageEncoder.ToJpegBytes(null, 10, 10));
        Assert.Empty(ImageEncoder.ToJpegBytes(new byte[10], 0, 10));
        Assert.Empty(ImageEncoder.ToJpegBytes(new byte[10], 10, 0));
        Assert.Empty(ImageEncoder.ToJpegBytes(new byte[10], -5, -5));
        Assert.Empty(ImageEncoder.ToJpegBytes(new byte[10], 10, 10)); // eksik bayt dizisi

        Assert.Equal(string.Empty, ImageEncoder.ToJpegBase64(null, 10, 10));
        Assert.Equal(string.Empty, ImageEncoder.ToJpegBase64(new byte[10], 0, 0));
    }
}
