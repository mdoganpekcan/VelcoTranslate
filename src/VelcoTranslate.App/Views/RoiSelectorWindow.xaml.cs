using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using VelcoTranslate.Core.Interop;
using VelcoTranslate.Core.Models;

namespace VelcoTranslate.App.Views;

public partial class RoiSelectorWindow : Window
{
    private readonly MonitorInfo? _targetMonitor;
    private Point _startPoint;
    private NativeMethods.POINT _startPhysical;
    private bool _isSelecting;

    public event Action<SubtitleRegion>? RegionSelected;
    public event Action? SelectionCancelled;

    public RoiSelectorWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    public RoiSelectorWindow(MonitorInfo targetMonitor) : this()
    {
        _targetMonitor = targetMonitor;
    }

    /// <summary>
    /// Spawns one native-DPI RoiSelectorWindow per physical monitor so mixed 2K/1080p/DPI
    /// setups never suffer WPF cross-monitor scaling distortion. Uses Win32 GetCursorPos
    /// for exact physical virtual-desktop pixel coordinates.
    /// </summary>
    public static SubtitleRegion? ShowMultiMonitorSelector()
    {
        var monitors = WindowHelper.GetMonitors();
        if (monitors.Count == 0) return null;

        SubtitleRegion? selected = null;
        var windows = new List<RoiSelectorWindow>(monitors.Count);
        var frame = new DispatcherFrame();
        bool closedAll = false;

        void CloseAll()
        {
            if (closedAll) return;
            closedAll = true;
            foreach (var w in windows)
            {
                try
                {
                    if (w.IsLoaded) w.Close();
                }
                catch { }
            }
            frame.Continue = false;
        }

        foreach (var mon in monitors)
        {
            var win = new RoiSelectorWindow(mon);
            win.RegionSelected += region =>
            {
                selected = region;
                CloseAll();
            };
            win.SelectionCancelled += CloseAll;
            win.Closed += (_, _) =>
            {
                if (!closedAll) CloseAll();
            };
            windows.Add(win);
        }

        foreach (var win in windows)
        {
            win.Show();
        }

        if (windows.Count > 0)
        {
            windows[0].Activate();
        }

        Dispatcher.PushFrame(frame);
        return selected;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        PositionToTargetMonitor();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        PositionToTargetMonitor();
    }

    private void PositionToTargetMonitor()
    {
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0) return;

        int x, y, w, h;
        if (_targetMonitor != null)
        {
            x = _targetMonitor.Left;
            y = _targetMonitor.Top;
            w = _targetMonitor.Width;
            h = _targetMonitor.Height;
        }
        else
        {
            x = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
            y = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
            w = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
            h = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);
        }

        if (w <= 0 || h <= 0)
        {
            x = 0; y = 0; w = 1920; h = 1080;
        }

        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_TOPMOST,
            x, y, w, h,
            NativeMethods.SWP_SHOWWINDOW
        );
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            _startPoint = e.GetPosition(OverlayCanvas);
            NativeMethods.GetCursorPos(out _startPhysical);
            _isSelecting = true;

            Canvas.SetLeft(SelectionBox, _startPoint.X);
            Canvas.SetTop(SelectionBox, _startPoint.Y);
            SelectionBox.Width = 0;
            SelectionBox.Height = 0;
            SelectionBox.Visibility = Visibility.Visible;
            CaptureMouse();
        }
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_isSelecting)
        {
            Point current = e.GetPosition(OverlayCanvas);

            double x = Math.Min(_startPoint.X, current.X);
            double y = Math.Min(_startPoint.Y, current.Y);
            double width = Math.Abs(current.X - _startPoint.X);
            double height = Math.Abs(current.Y - _startPoint.Y);

            Canvas.SetLeft(SelectionBox, x);
            Canvas.SetTop(SelectionBox, y);
            SelectionBox.Width = width;
            SelectionBox.Height = height;
        }
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_isSelecting)
        {
            _isSelecting = false;
            ReleaseMouseCapture();

            NativeMethods.GetCursorPos(out var endPhysical);
            Point current = e.GetPosition(OverlayCanvas);
            double logicalW = Math.Abs(current.X - _startPoint.X);

            int physX = Math.Min(_startPhysical.X, endPhysical.X);
            int physY = Math.Min(_startPhysical.Y, endPhysical.Y);
            int physW = Math.Abs(endPhysical.X - _startPhysical.X);
            int physH = Math.Abs(endPhysical.Y - _startPhysical.Y);

            if (physW > 20 && physH > 10)
            {
                double dpiScale = logicalW > 1.0 ? physW / logicalW : 1.0;
                var region = new SubtitleRegion(physX, physY, physW, physH, dpiScale);
                RegionSelected?.Invoke(region);
            }
            else
            {
                SelectionCancelled?.Invoke();
            }
        }
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            _isSelecting = false;
            ReleaseMouseCapture();
            SelectionCancelled?.Invoke();
        }
    }
}
