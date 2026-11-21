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

    /// <summary>
    /// Captures the full client area of a target window directly via PrintWindow / PW_RENDERFULLCONTENT.
    /// This reads the window's own drawing context, so overlay windows (including SubtitleOverlayWindow)
    /// sitting on top of the target are never captured — satisfying the Self-OCR Loop rule:
    /// the capture engine never sees its own translation overlay, only the original English subtitles.
    /// </summary>
    public byte[]? CaptureWindowBgra(nint hwnd, out int actualWidth, out int actualHeight)
    {
        actualWidth = 0;
        actualHeight = 0;

        if (hwnd == 0)
        {
            return null;
        }

        lock (_lock)
        {
            // Get the window's client rectangle (inner drawing area, excludes title bar/borders)
            if (!NativeMethods.GetClientRect(hwnd, out var rect))
            {
                return null;
            }

            int width = rect.Right - rect.Left;
            int height = rect.Bottom - rect.Top;
            if (width <= 0 || height <= 0)
            {
                return null;
            }

            int requiredBytes = width * height * 4;
            if (_pixelBuffer.Length != requiredBytes)
            {
                _pixelBuffer = new byte[requiredBytes];
            }

            nint hdcWindow = NativeMethods.GetDC(hwnd);
            if (hdcWindow == 0)
            {
                return null;
            }

            nint hdcDest = NativeMethods.CreateCompatibleDC(hdcWindow);
            nint hBitmap = NativeMethods.CreateCompatibleBitmap(hdcWindow, width, height);
            nint hOldBitmap = NativeMethods.SelectObject(hdcDest, hBitmap);

            try
            {
                // PrintWindow with PW_RENDERFULLCONTENT captures the window's own drawing context,
                // excluding layered/transparent overlay windows on top of it.
                bool printed = WindowHelper.PrintWindow(hwnd, hdcDest, WindowHelper.PW_RENDERFULLCONTENT);

                if (!printed)
                {
                    return null;
                }

                var bmi = new NativeMethods.BITMAPINFO();
                bmi.bmiHeader.biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>();
                bmi.bmiHeader.biWidth = width;
                bmi.bmiHeader.biHeight = -height; // Top-down
                bmi.bmiHeader.biPlanes = 1;
                bmi.bmiHeader.biBitCount = 32;
                bmi.bmiHeader.biCompression = NativeMethods.BI_RGB;

                int lines = NativeMethods.GetDIBits(
                    hdcDest,
                    hBitmap,
                    0,
                    (uint)height,
                    _pixelBuffer,
                    ref bmi,
                    NativeMethods.DIB_RGB_COLORS
                );

                if (lines > 0)
                {
                    actualWidth = width;
                    actualHeight = height;
                    return _pixelBuffer;
                }

                return null;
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
                NativeMethods.ReleaseDC(hwnd, hdcWindow);
            }
        }
    }
}
