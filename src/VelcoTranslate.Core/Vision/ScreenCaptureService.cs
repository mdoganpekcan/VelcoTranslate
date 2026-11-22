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
                    if (lines > 0 && !IsFrameBlack(_pixelBuffer, width, height))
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
                    if (lines > 0 && !IsFrameBlack(_pixelBuffer, width, height))
                    {
                        actualWidth = width;
                        actualHeight = height;
                        return _pixelBuffer;
                    }
                }

                // Tier 3: Direct window DC BitBlt
                NativeMethods.BitBlt(
                    hdcDest, 0, 0, width, height,
                    hdcWindow, 0, 0,
                    NativeMethods.SRCCOPY);
                lines = NativeMethods.GetDIBits(
                    hdcDest, hBitmap, 0, (uint)height, _pixelBuffer, ref bmi, NativeMethods.DIB_RGB_COLORS);
                if (lines > 0 && !IsFrameBlack(_pixelBuffer, width, height))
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

    private static bool IsFrameBlack(byte[] buffer, int width, int height)
    {
        if (buffer == null || buffer.Length < width * height * 4) return true;
        int stride = width * 4;
        for (int y = 0; y < height; y++)
        {
            int rowOffset = y * stride;
            for (int x = 0; x < stride; x += 4)
            {
                // BGRA layout: B, G, R, A — any non-zero channel means the frame is not black.
                if (buffer[rowOffset + x] != 0 ||
                    buffer[rowOffset + x + 1] != 0 ||
                    buffer[rowOffset + x + 2] != 0)
                {
                    return false;
                }
            }
        }
        return true;
    }

        /// <summary>
        /// Maps a screen-space subtitle ROI to client-area coordinates using the window's client origin
        /// (retrieved via Win32 ClientToScreen), then clamps to the client bounds. This correctly handles
        /// negative monitor coordinates (multi-monitor setups) and title-bar / border offsets.
        /// </summary>
        public static SubtitleRegion MapScreenRoiToClient(
            SubtitleRegion screenRoi,
            int clientOriginX,
            int clientOriginY,
            int clientWidth,
            int clientHeight)
        {
            int relX = screenRoi.X - clientOriginX;
            int relY = screenRoi.Y - clientOriginY;

            int clampedX = Math.Clamp(relX, 0, clientWidth);
            int clampedY = Math.Clamp(relY, 0, clientHeight);

            int right = Math.Clamp(screenRoi.X + screenRoi.Width - clientOriginX, 0, clientWidth);
            int bottom = Math.Clamp(screenRoi.Y + screenRoi.Height - clientOriginY, 0, clientHeight);

            int cropWidth = right - clampedX;
            int cropHeight = bottom - clampedY;

            return new SubtitleRegion(clampedX, clampedY, Math.Max(0, cropWidth), Math.Max(0, cropHeight));
        }

        /// <summary>
        /// Captures the target window's client area and crops to the subtitle ROI so WinRT OCR
        /// reads only the subtitle region instead of the full 1080p window.
        /// The ROI is given in screen coordinates; it is mapped to client coordinates via ClientToScreen
        /// (accounting for title bar, borders, and negative monitor offsets) before cropping.
        /// </summary>
        public byte[]? CaptureWindowRegionBgra(nint hwnd, SubtitleRegion region, out int w, out int h)
        {
            w = 0;
            h = 0;

            if (hwnd == 0 || !region.IsValid)
            {
                return null;
            }

            var full = CaptureWindowBgra(hwnd, out int fullWidth, out int fullHeight);
            if (full == null || full.Length == 0)
            {
                return CaptureRegionBgra(region, out w, out h);
            }

            // Resolve the window's client origin in screen coordinates (title bar + border offset included).
            NativeMethods.POINT clientOrigin = new() { X = 0, Y = 0 };
            NativeMethods.ClientToScreen(hwnd, ref clientOrigin);

            // Map screen ROI -> client ROI, clamped to the captured client area.
            SubtitleRegion clientRoi = MapScreenRoiToClient(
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

            int stride = fullWidth * 4; // 32-bit BGRA
            var cropped = new byte[cropWidth * cropHeight * 4];

            for (int row = 0; row < cropHeight; row++)
            {
                int srcOffset = ((y + row) * stride) + (x * 4);
                int dstOffset = row * cropWidth * 4;
                Array.Copy(full, srcOffset, cropped, dstOffset, cropWidth * 4);
            }

            w = cropWidth;
            h = cropHeight;
            return cropped;
        }
    }
