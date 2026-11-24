using System.Runtime.InteropServices;
using VelcoTranslate.Core.Interop;
using VelcoTranslate.Core.Models;

namespace VelcoTranslate.Core.Vision;

/// <summary>
/// Legacy/fallback GDI screen capture provider using Win32 BitBlt and PrintWindow/GetDIBits.
/// Reuses internal pixel and crop buffers to maintain zero per-frame heap allocations when dimensions are stable.
/// </summary>
public sealed class GdiScreenCaptureProvider : IScreenCaptureProvider
{
    private byte[] _pixelBuffer = Array.Empty<byte>();
    private byte[] _cropBuffer = Array.Empty<byte>();
    private readonly object _lock = new();
    private bool _disposed;

    public string ProviderName => "GDI";

    public bool IsSupported => OperatingSystem.IsWindows();

    /// <summary>
    /// Captures the specified region of the screen directly into a 32-bit BGRA byte array via GetDIBits.
    /// Execution time: ~2-3 ms. Zero GDI+ / System.Drawing dependencies.
    /// </summary>
    public byte[]? CaptureRegionBgra(SubtitleRegion region, out int actualWidth, out int actualHeight)
    {
        actualWidth = region.Width;
        actualHeight = region.Height;

        if (_disposed || actualWidth <= 0 || actualHeight <= 0)
        {
            return null;
        }

        lock (_lock)
        {
            if (_disposed)
            {
                return null;
            }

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
                ScreenCaptureService.BitBltSrcCopy(
                    hdcDest, 0, 0, actualWidth, actualHeight,
                    hdcSrc, region.X, region.Y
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
    /// Falls back through PrintWindow(0) and direct window DC BitBlt if earlier tiers return black frames.
    /// </summary>
    public byte[]? CaptureWindowBgra(nint hwnd, out int actualWidth, out int actualHeight)
    {
        actualWidth = 0;
        actualHeight = 0;

        if (_disposed || hwnd == 0)
        {
            return null;
        }

        lock (_lock)
        {
            if (_disposed)
            {
                return null;
            }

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
                var bmi = new NativeMethods.BITMAPINFO();
                bmi.bmiHeader.biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>();
                bmi.bmiHeader.biWidth = width;
                bmi.bmiHeader.biHeight = -height; // Top-down
                bmi.bmiHeader.biPlanes = 1;
                bmi.bmiHeader.biBitCount = 32;
                bmi.bmiHeader.biCompression = NativeMethods.BI_RGB;

                int lines = 0;

                // Tier 1: PrintWindow with PW_RENDERFULLCONTENT
                if (WindowHelper.PrintWindow(hwnd, hdcDest, WindowHelper.PW_RENDERFULLCONTENT))
                {
                    lines = NativeMethods.GetDIBits(
                        hdcDest, hBitmap, 0, (uint)height, _pixelBuffer, ref bmi, NativeMethods.DIB_RGB_COLORS);
                    if (lines > 0 && !ScreenCaptureService.IsFrameBlack(_pixelBuffer, width, height))
                    {
                        actualWidth = width;
                        actualHeight = height;
                        return _pixelBuffer;
                    }
                }

                // Tier 2: PrintWindow with default flags (0)
                if (WindowHelper.PrintWindow(hwnd, hdcDest, 0))
                {
                    lines = NativeMethods.GetDIBits(
                        hdcDest, hBitmap, 0, (uint)height, _pixelBuffer, ref bmi, NativeMethods.DIB_RGB_COLORS);
                    if (lines > 0 && !ScreenCaptureService.IsFrameBlack(_pixelBuffer, width, height))
                    {
                        actualWidth = width;
                        actualHeight = height;
                        return _pixelBuffer;
                    }
                }

                // Tier 3: Direct window DC BitBlt
                ScreenCaptureService.BitBltSrcCopy(
                    hdcDest, 0, 0, width, height,
                    hdcWindow, 0, 0);
                lines = NativeMethods.GetDIBits(
                    hdcDest, hBitmap, 0, (uint)height, _pixelBuffer, ref bmi, NativeMethods.DIB_RGB_COLORS);
                if (lines > 0 && !ScreenCaptureService.IsFrameBlack(_pixelBuffer, width, height))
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

    /// <summary>
    /// Captures the target window's client area and crops to the screen-space subtitle ROI
    /// mapped via ClientToScreen (Per-Monitor DPI V2 compatible).
    /// Falls back to desktop region BitBlt if window capture returns null.
    /// </summary>
    public byte[]? CaptureWindowRegionBgra(nint hwnd, SubtitleRegion region, out int actualWidth, out int actualHeight)
    {
        actualWidth = 0;
        actualHeight = 0;

        if (_disposed || hwnd == 0 || !region.IsValid)
        {
            return null;
        }

        lock (_lock)
        {
            if (_disposed)
            {
                return null;
            }

            var full = CaptureWindowBgra(hwnd, out int fullWidth, out int fullHeight);
            if (full == null || full.Length == 0)
            {
                return CaptureRegionBgra(region, out actualWidth, out actualHeight);
            }

            // Resolve the window's client origin in screen coordinates (title bar + border offset included).
            NativeMethods.POINT clientOrigin = new() { X = 0, Y = 0 };
            NativeMethods.ClientToScreen(hwnd, ref clientOrigin);

            // Map screen ROI -> client ROI, clamped to the captured client area.
            SubtitleRegion clientRoi = ScreenCaptureService.MapScreenRoiToClient(
                region, clientOrigin.X, clientOrigin.Y, fullWidth, fullHeight);
            if (!clientRoi.IsValid)
            {
                return null;
            }

            int x = Math.Clamp(clientRoi.X, 0, fullWidth);
            int y = Math.Clamp(clientRoi.Y, 0, fullHeight);
            int right = Math.Clamp(clientRoi.X + clientRoi.Width, 0, fullWidth);
            int bottom = Math.Clamp(clientRoi.Y + clientRoi.Height, 0, fullHeight);

            int cropWidth = right - x;
            int cropHeight = bottom - y;
            if (cropWidth <= 0 || cropHeight <= 0)
            {
                return null;
            }

            int requiredCropBytes = cropWidth * cropHeight * 4;
            if (_cropBuffer.Length != requiredCropBytes)
            {
                _cropBuffer = new byte[requiredCropBytes];
            }

            int stride = fullWidth * 4; // 32-bit BGRA
            int cropStride = cropWidth * 4;

            for (int row = 0; row < cropHeight; row++)
            {
                int srcOffset = ((y + row) * stride) + (x * 4);
                int dstOffset = row * cropStride;
                Buffer.BlockCopy(full, srcOffset, _cropBuffer, dstOffset, cropStride);
            }

            actualWidth = cropWidth;
            actualHeight = cropHeight;
            return _cropBuffer;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _pixelBuffer = Array.Empty<byte>();
            _cropBuffer = Array.Empty<byte>();
        }
    }
}
