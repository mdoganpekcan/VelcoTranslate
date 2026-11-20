using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace VelcoTranslate.Core.Interop;

public record WindowInfo(nint Hwnd, string Title, string ProcessName, int Left, int Top, int Width, int Height)
{
    public override string ToString() => string.IsNullOrWhiteSpace(Title) ? ProcessName : $"{Title} ({ProcessName})";
}

public static class WindowHelper
{
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);

    private delegate bool EnumWindowsProc(nint hWnd, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetWindowText(nint hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowTextLength(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetWindowRect(nint hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PrintWindow(nint hwnd, nint hdcBlt, uint nFlags);

    public const uint PW_RENDERFULLCONTENT = 0x00000002;

    public static List<WindowInfo> GetRunningWindows()
    {
        var list = new List<WindowInfo>();
        nint shellWindow = NativeMethods.GetDesktopWindow();

        EnumWindows((hwnd, _) =>
        {
            if (hwnd == shellWindow || !IsWindowVisible(hwnd)) return true;

            int len = GetWindowTextLength(hwnd);
            if (len == 0) return true;

            var sb = new StringBuilder(len + 1);
            GetWindowText(hwnd, sb, sb.Capacity);
            string title = sb.ToString().Trim();

            if (string.IsNullOrWhiteSpace(title) ||
                title == "Program Manager" ||
                title == "Settings" ||
                title.StartsWith("VelcoTranslate"))
            {
                return true;
            }

            GetWindowThreadProcessId(hwnd, out uint pid);
            string processName = "Unknown";
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                processName = proc.ProcessName;
            }
            catch
            {
                // Process exited or access denied
            }

            RECT rect;
            if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out rect, Marshal.SizeOf<RECT>()) != 0)
            {
                GetWindowRect(hwnd, out rect);
            }

            if (rect.Width > 100 && rect.Height > 100)
            {
                list.Add(new WindowInfo(hwnd, title, processName, rect.Left, rect.Top, rect.Width, rect.Height));
            }

            return true;
        }, 0);

        return list.OrderBy(w => w.Title).ToList();
    }

    public static RECT GetActualWindowRect(nint hwnd)
    {
        RECT rect;
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out rect, Marshal.SizeOf<RECT>()) != 0)
        {
            GetWindowRect(hwnd, out rect);
        }
        return rect;
    }
}
