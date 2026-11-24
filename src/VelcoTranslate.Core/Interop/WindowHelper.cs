using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace VelcoTranslate.Core.Interop;

public record WindowInfo(nint Hwnd, string Title, string ProcessName, int Left, int Top, int Width, int Height)
{
    public override string ToString() => string.IsNullOrWhiteSpace(Title) ? ProcessName : $"{Title} ({ProcessName})";
}

public record MonitorInfo(int Index, string Name, bool IsPrimary, int Left, int Top, int Width, int Height)
{
    public string DisplayLabel => IsPrimary
        ? $"🖥️ Monitör {Index + 1}: {Width}x{Height} (Ana Ekran)"
        : $"🖥️ Monitör {Index + 1}: {Width}x{Height}";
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
    private const uint MONITORINFOF_PRIMARY = 0x00000001;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ShowWindow(nint hWnd, int nCmdShow);

    public const int SW_RESTORE = 9;
    public const int SW_SHOW = 5;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsIconic(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool BringWindowToTop(nint hWnd);

    [DllImport("user32.dll")]
    public static extern void SwitchToThisWindow(nint hWnd, bool fAltTab);

    [DllImport("user32.dll")]
    public static extern nint GetForegroundWindow();

    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll")]
    public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, nuint dwExtraInfo);

    public static void BringWindowToFront(nint hwnd)
    {
        if (hwnd == 0) return;

        if (IsIconic(hwnd))
            ShowWindow(hwnd, SW_RESTORE);
        else
            ShowWindow(hwnd, SW_SHOW);

        nint foreground = GetForegroundWindow();
        uint currentThreadId = GetCurrentThreadId();
        uint foregroundThreadId = GetWindowThreadProcessId(foreground, out _);

        if (currentThreadId != foregroundThreadId && foregroundThreadId != 0)
        {
            AttachThreadInput(currentThreadId, foregroundThreadId, true);
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
            AttachThreadInput(currentThreadId, foregroundThreadId, false);
        }
        else
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }

        SwitchToThisWindow(hwnd, true);

        if (GetForegroundWindow() != hwnd)
        {
            keybd_event(0x12, 0, 0, 0);
            keybd_event(0x12, 0, 2, 0);
            SetForegroundWindow(hwnd);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    private delegate bool MonitorEnumProc(nint hMonitor, nint hdcMonitor, ref RECT lprcMonitor, nint dwData);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(nint hdc, nint lprcClip, MonitorEnumProc lpfnEnum, nint dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint hMonitor, ref MONITORINFOEX lpmi);

    public static List<MonitorInfo> GetMonitors()
    {
        var monitors = new List<MonitorInfo>();
        int idx = 0;

        EnumDisplayMonitors(0, 0, (nint hMon, nint _, ref RECT _, nint _) =>
        {
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(hMon, ref info))
            {
                bool isPrimary = (info.dwFlags & MONITORINFOF_PRIMARY) != 0;
                int w = info.rcMonitor.Width;
                int h = info.rcMonitor.Height;
                if (w > 0 && h > 0)
                {
                    monitors.Add(new MonitorInfo(
                        idx++,
                        string.IsNullOrWhiteSpace(info.szDevice) ? $"DISPLAY{idx}" : info.szDevice,
                        isPrimary,
                        info.rcMonitor.Left,
                        info.rcMonitor.Top,
                        w,
                        h
                    ));
                }
            }
            return true;
        }, 0);

        if (monitors.Count == 0)
        {
            monitors.Add(new MonitorInfo(0, "DISPLAY1", true, 0, 0, 1920, 1080));
        }

        // Keep primary monitor first for consistent UX
        var ordered = monitors.OrderByDescending(m => m.IsPrimary).ThenBy(m => m.Left).ToList();
        for (int i = 0; i < ordered.Count; i++)
        {
            ordered[i] = ordered[i] with { Index = i };
        }
        return ordered;
    }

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

    /// <summary>
    /// Safely resolves the current foreground window's handle, process name, and title.
    /// Returns <c>null</c> if no foreground window exists or if the owning process exited/denies access.
    /// </summary>
    public static (nint Hwnd, string ProcessName, string Title)? GetForegroundProcessInfo()
    {
        try
        {
            nint hwnd = GetForegroundWindow();
            if (hwnd == 0) return null;

            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return null;

            string processName;
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                processName = proc.ProcessName;
            }
            catch
            {
                return null;
            }

            if (string.IsNullOrWhiteSpace(processName)) return null;

            string title = string.Empty;
            try
            {
                int len = GetWindowTextLength(hwnd);
                if (len > 0)
                {
                    var sb = new StringBuilder(len + 1);
                    GetWindowText(hwnd, sb, sb.Capacity);
                    title = sb.ToString().Trim();
                }
            }
            catch
            {
                // Window title is best-effort
            }

            return (hwnd, processName, title);
        }
        catch
        {
            return null;
        }
    }
}
