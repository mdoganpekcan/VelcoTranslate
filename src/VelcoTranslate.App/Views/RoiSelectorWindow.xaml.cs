using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using VelcoTranslate.Core.Interop;
using VelcoTranslate.Core.Models;

namespace VelcoTranslate.App.Views;

public partial class RoiSelectorWindow : Window
{
    private Point _startPoint;
    private bool _isSelecting;

    public event Action<SubtitleRegion>? RegionSelected;

    public RoiSelectorWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        SpanAllMonitors();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SpanAllMonitors();
    }

    private void SpanAllMonitors()
    {
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0) return;

        int virtX = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        int virtY = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        int virtW = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
        int virtH = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);

        if (virtW <= 0 || virtH <= 0)
        {
            virtX = 0;
            virtY = 0;
            virtW = 1920;
            virtH = 1080;
        }

        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_TOPMOST,
            virtX,
            virtY,
            virtW,
            virtH,
            NativeMethods.SWP_SHOWWINDOW
        );
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            _startPoint = e.GetPosition(OverlayCanvas);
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

            Point current = e.GetPosition(OverlayCanvas);
            double w = Math.Abs(current.X - _startPoint.X);
            double h = Math.Abs(current.Y - _startPoint.Y);

            if (w > 20 && h > 10)
            {
                double left = Math.Min(_startPoint.X, current.X);
                double top = Math.Min(_startPoint.Y, current.Y);

                // PointToScreen converts WPF logical coordinates directly to exact physical virtual-desktop pixels
                // (automatically handles negative left-monitor coordinates and mixed PerMonitorV2 DPIs!)
                Point topLeftScreen = OverlayCanvas.PointToScreen(new Point(left, top));
                Point bottomRightScreen = OverlayCanvas.PointToScreen(new Point(left + w, top + h));

                int physX = (int)Math.Round(topLeftScreen.X);
                int physY = (int)Math.Round(topLeftScreen.Y);
                int physW = Math.Max(24, (int)Math.Round(bottomRightScreen.X - topLeftScreen.X));
                int physH = Math.Max(16, (int)Math.Round(bottomRightScreen.Y - topLeftScreen.Y));

                double dpiScale = w > 0 ? physW / w : 1.0;
                var region = new SubtitleRegion(physX, physY, physW, physH, dpiScale);
                RegionSelected?.Invoke(region);
            }

            Close();
        }
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            _isSelecting = false;
            ReleaseMouseCapture();
            Close();
        }
    }
}
