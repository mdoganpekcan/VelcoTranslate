using System;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace VelcoTranslate.Core.Vision;

/// <summary>
/// Oyun altyazı alanı ham BGRA piksellerini JPEG baytlarına ve Base64 dizgesine dönüştüren yardımcı sınıf.
/// </summary>
public static class ImageEncoder
{
    public static byte[] ToJpegBytes(byte[]? bgraPixels, int width, int height, int quality = 75)
    {
        if (bgraPixels == null || bgraPixels.Length == 0 || width <= 0 || height <= 0)
        {
            return Array.Empty<byte>();
        }

        int expectedLength = width * height * 4;
        if (bgraPixels.Length < expectedLength)
        {
            return Array.Empty<byte>();
        }

        try
        {
            using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
            Marshal.Copy(bgraPixels, 0, bitmap.GetPixels(), expectedLength);

            using var image = SKImage.FromBitmap(bitmap);
            if (image == null) return Array.Empty<byte>();

            using var data = image.Encode(SKEncodedImageFormat.Jpeg, Math.Clamp(quality, 10, 100));
            return data?.ToArray() ?? Array.Empty<byte>();
        }
        catch
        {
            return Array.Empty<byte>();
        }
    }

    public static string ToJpegBase64(byte[]? bgraPixels, int width, int height, int quality = 75)
    {
        byte[] bytes = ToJpegBytes(bgraPixels, width, height, quality);
        if (bytes.Length == 0) return string.Empty;
        return Convert.ToBase64String(bytes);
    }
}
