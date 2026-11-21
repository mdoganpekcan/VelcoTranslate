using System.Runtime.InteropServices;
using VelcoTranslate.Core.Interop;
using VelcoTranslate.Core.Models;

namespace VelcoTranslate.Core.Vision;

public class ScreenCaptureService
{
    private byte[] _pixelBuffer = Array.Empty<byte>();
    private readonly object _lock = new();

    /// <summary>
    /// Captures the specified region of the screen directly into a 32-bit BGRA byte array via GetDIBits.
    /// Execution time: ~2-3 ms. Zero GDI+ / System.Drawing dependencies.
    /// </summary>
    public byte[]? CaptureRegionBgra(SubtitleRegion region, out int actualWidth, out int actualHeight)
    {
        actualWidth = region.Width;
        actualHeight = region.Height;

        if (actualWidth <= 0 || actualHeight <= 0)
        {
            return null;
        }

        lock (_lock)
        {
            int requiredBytes = actualWidth * actualHeight * 4;
            if (_pixelBuffer.Length != requiredBytes)
            {
                _pixelBuffer = new byte[requiredBytes];
            }

            nint hDesktop = NativeMethods.GetDesktopWindow();
            nint hdcSrc = NativeMethods.GetDC(hDesktop);
            nint hdcDest = NativeMethods.CreateCompatibleDC(hdcSrc);
            nint hBitmap = NativeMethods.CreateCompatibleBitmap(hdcSrc, actualWidth, actualHeight);
            nint hOldBitmap = NativeMethods.SelectObject(hdcDest, hBitmap);

            try
            {
                // BitBlt capture from screen into memory DC.
                // Using SRCCOPY without CAPTUREBLT ensures transparent layered overlay windows
                // (e.g. SubtitleOverlayWindow) are never captured into the OCR buffer.
                NativeMethods.BitBlt(
                    hdcDest, 0, 0, actualWidth, actualHeight,
                    hdcSrc, region.X, region.Y,
                    NativeMethods.SRCCOPY
                );

                // Configure BITMAPINFO for top-down 32-bit BGRA (negative height specifies top-down)
                var bmi = new NativeMethods.BITMAPINFO();
                bmi.bmiHeader.biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>();
                bmi.bmiHeader.biWidth = actualWidth;
                bmi.bmiHeader.biHeight = -actualHeight; // Top-down
                bmi.bmiHeader.biPlanes = 1;
                bmi.bmiHeader.biBitCount = 32;
                bmi.bmiHeader.biCompression = NativeMethods.BI_RGB;

                int lines = NativeMethods.GetDIBits(
                    hdcDest,
                    hBitmap,
                    0,
                    (uint)actualHeight,
                    _pixelBuffer,
                    ref bmi,
                    NativeMethods.DIB_RGB_COLORS
                );

                return lines > 0 ? _pixelBuffer : null;
            }
            catch
            {
                return null;
            }
            finally
            {
                NativeMethods.SelectObject(hdcDest, hOldBitmap);
                NativeMethods.DeleteObject(hBitmap);
                NativeMethods.DeleteDC(hdcDest);
                NativeMethods.ReleaseDC(hDesktop, hdcSrc);
            }
        }
    }
}
